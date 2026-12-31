#!/usr/bin/env bash
# Installs the chart in a cluster of its own, next to a PostgreSQL and a Dependency-Track, with invented data. It needs docker, kind, kubectl, helm and openssl
#   install.tests.sh          builds the images from the source
#   install.tests.sh 1.2.3    takes the published ones of that version
# KEEP_CLUSTER=true leaves the cluster for a look
set -euo pipefail

cd "$(dirname "$0")/../.."
version=${1:-}
name=vh-chart-test
. tests/chart/cluster/common.sh

step "Dependency-Track"
k --namespace sources apply -f "$files/dependency-track.yaml"
k --namespace sources rollout status deployment/dependency-track --timeout=10m
tools pwsh -NoProfile /compose/prepare.ps1

tools cat /keys/dependency-track.env | sed 's/^[^=]*=//' > "$work/reading-key"
openssl rand -hex 32 > "$work/plugin-key"
echo 'Host=database-of-vardhall.sources;Database=vardhall;Username=vardhall;Password=vardhall;SSL Mode=VerifyFull;Maximum Pool Size=50' > "$work/connection"
k --namespace vardhall create secret generic vardhall-dependency-track --from-file="$work/reading-key"
k --namespace vardhall create secret generic vardhall-plugins --from-file="$work/plugin-key"
k --namespace vardhall create secret generic vardhall-postgresql --from-file="$work/connection"
k --namespace vardhall create configmap certificates --from-file="$work/ca.crt"
k --namespace vardhall create configmap support-dates --from-file="$files/support-dates.json"
k --namespace vardhall create configmap rules --from-file="$files/rules.json"

step "Without its database, the hub does not start"
values=(--values tests/chart/own.yaml --values "$files/values.yaml" --set "image.tag=$version,proxyNetworks[0]=$proxy/32")
mirror=(--values "$files/mirror.yaml")
h install vardhall charts/vardhall "${values[@]}" "${mirror[@]}"
for _ in $(seq 60); do
  k --namespace vardhall logs vardhall-hub-0 --container setup > "$work/setup.log" 2> /dev/null || true
  if grep -q 'The database cannot be used' "$work/setup.log"; then
    break
  fi
  sleep 2
done
cat "$work/setup.log"
grep -q 'The database cannot be used' "$work/setup.log"
k --namespace vardhall get pods --selector app.kubernetes.io/component=hub --output jsonpath='{.items[0].status.containerStatuses[0].state}' | grep PodInitializing

step "It starts by itself when the database is there"
k --namespace sources expose deployment database --name database-of-vardhall --port 5432
k --namespace vardhall wait --for=condition=Available --timeout=10m deployment --all
hub_is_ready
k --namespace vardhall get pods

step "The first visit"
link=$(k --namespace vardhall exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin | grep '^link#')
tools pwsh -NoProfile /compose/visit.ps1 -Hub "$hub" -Link "$link" -Address "$(k --namespace sources get pods --selector app=tools --output jsonpath='{.items[0].status.podIP}')"
# The largest body that the hub takes is 30 MB. It has read this one when it says that it is no SBOM
send_zeros() {
  tools sh -c "head -c 28M /dev/zero | curl --silent --cacert /authority/ca.crt --output /dev/null --write-out '%{http_code}' --header \"Authorization: Bearer \$(cat /keys/Upload)\" --data-binary @- '$hub/api/v1/uploads?name=invented&version=1'"
}
# The first argument is the expected answer. A new setting of the Ingress needs a moment
expect_answer() {
  local answer
  for _ in $(seq 10); do
    answer=$(send_zeros) || true
    if [ "$answer" = "$1" ]; then
      return
    fi
    sleep 2
  done
  echo "The answer to 28 MB is $answer, not $1"
  return 1
}
expect_answer 400

step "The plugins read their sources, with the certificate that only the chart gave them"
for plugin in end-of-life fixed-versions kubernetes; do
  for _ in $(seq 30); do
    k --namespace vardhall logs "deployment/vardhall-$plugin-plugin" > "$work/plugin.log"
    if grep -q 'were downloaded' "$work/plugin.log"; then
      break
    fi
    sleep 2
  done
  grep 'were downloaded' "$work/plugin.log"
done

step "An upload"
tools sh -c "VARDHALL_HUB_KEY=\$(cat /keys/Upload) vardhall upload --sbom shop-1.5.0.cdx.json --name registry.example.com/web/shop --version 1.5.0 --latest --hub $hub"

step "The same again changes nothing"
pods() { k --namespace vardhall get pods --output jsonpath='{range .items[*]}{.metadata.uid} {.status.containerStatuses[*].restartCount}{"\n"}{end}' | sort; }
pods > "$work/before"
test "$(grep -c ' 0$' "$work/before")" = 5
h upgrade vardhall charts/vardhall "${values[@]}" "${mirror[@]}" > /dev/null
sleep 5
pods | diff "$work/before" -

step "Never two hubs: an update, a broken one, back to the one before, and a deleted pod"
# What runs on the node, because a pod that ends still counts
docker exec "$name-control-plane" sh -c 'while [ ! -e /stop ]; do crictl ps --quiet --name "^(setup|hub)$" | wc -l; sleep 0.2; done' > "$work/hubs" &
watch=$!
h upgrade vardhall charts/vardhall "${values[@]}" "${mirror[@]}" --set hub.auditDays=30 > /dev/null
hub_is_ready
updated=$(hub_id)
h upgrade vardhall charts/vardhall "${values[@]}" "${mirror[@]}" --set hub.rules.configMap=missing > /dev/null
for _ in $(seq 60); do
  k --namespace vardhall get events --field-selector involvedObject.name=vardhall-hub-0,reason=FailedMount > "$work/events" 2> /dev/null
  if grep -q '"missing" not found' "$work/events"; then
    break
  fi
  sleep 2
done
grep '"missing" not found' "$work/events"
h rollback vardhall
hub_is_ready
k --namespace vardhall get pod vardhall-hub-0 --output jsonpath='{.spec.containers[0].args}' | grep -o 'audit-days=30'
corrected=$(hub_id)
test "$corrected" != "$updated"
# The hub is frozen, so it takes the whole 10 seconds to stop, which is long enough to see a second one
docker exec "$name-control-plane" pkill -STOP -f vardhall-hub.dll
# The next hub asks the plugins again, instead of five minutes after the last time
k --namespace sources exec deployment/database -- sh -c "PGPASSWORD=vardhall psql -h 127.0.0.1 -U vardhall -d vardhall -c 'DELETE FROM plugin_answers'"
k --namespace vardhall delete pod vardhall-hub-0 --grace-period=10
k --namespace vardhall wait --for=create --timeout=1m pod/vardhall-hub-0
k --namespace vardhall wait --for=condition=Ready --timeout=5m pod/vardhall-hub-0
test "$(hub_id)" != "$corrected"
docker exec "$name-control-plane" touch /stop
wait "$watch"
test "$(sort -nu "$work/hubs" | tail -1)" = 1

step "The upload, with an own support date"
# The own date, and not the one of the mirror
for _ in $(seq 60); do
  tools sh -c "curl --silent --fail --cacert /authority/ca.crt --header \"Authorization: Bearer \$(cat /keys/Read)\" '$hub/api/support?use=Newest'" > "$work/support.json" || true
  if grep -q '2032-04-30' "$work/support.json"; then
    break
  fi
  sleep 2
done
grep -o '"lastDay":"2032-04-30"' "$work/support.json"

step "Who can connect to whom"
# With the default rule for the sources, while the rest of the test has the one for the mirror.
# The proxy has no network of its own, so only its name keeps the other pods away from the hub
inside=(--set "proxyNetworks[0]=$(k get nodes --output jsonpath='{.items[0].spec.podCIDR}')")
named=(--set-json 'networkPolicies.proxy=[{"namespaceSelector":{"matchLabels":{"kubernetes.io/metadata.name":"ingress"}}}]')
h upgrade vardhall charts/vardhall "${values[@]}" "${inside[@]}" "${named[@]}" > /dev/null
hub_is_ready
plugins=(dependency-track-plugin end-of-life-plugin fixed-versions-plugin kubernetes-plugin)
add_probes hub "${plugins[@]}"
for app in database mirror dependency-track; do
  ip[$app]=$(k --namespace sources get pods --selector "app=$app" --output jsonpath='{.items[0].status.podIP}')
done
ip[dns]=$(k --namespace kube-system get pods --selector k8s-app=kube-dns --output jsonpath='{.items[0].status.podIP}')
ip[proxy]=$proxy
ip[kubernetes]=$(k --namespace default get service kubernetes --output jsonpath='{.spec.clusterIP}')
ip[internet]=$internet

for part in hub "${plugins[@]}"; do
  echo "$part dns 53"
done > "$work/needed"
for plugin in "${plugins[@]}"; do
  echo "hub $plugin 8080"
done >> "$work/needed"
cat >> "$work/needed" <<'LINES'
hub database 5432
dependency-track-plugin dependency-track 8080
LINES
{
  echo "other-namespace hub 8080"
  echo "hub dependency-track 8080"
  for plugin in "${plugins[@]}"; do
    echo "other-namespace $plugin 8080"
    echo "$plugin hub 8080"
    echo "$plugin database 5432"
    for other in "${plugins[@]}"; do
      if [ "$plugin" != "$other" ]; then
        echo "$plugin $other 8080"
      fi
    done
    if [ "$plugin" != dependency-track-plugin ]; then
      echo "$plugin dependency-track 8080"
      # The port of the public sources, at a private address
      echo "$plugin proxy 443"
    fi
    echo "$plugin internet 80"
    echo "$plugin kubernetes 443"
  done
  for part in hub dependency-track-plugin; do
    echo "$part mirror 8443"
    echo "$part internet 443"
  done
} > "$work/forbidden"
expect() { sed "s/\$/ $2/" "$work/$1" | expect_connections; }

expect needed open
expect forbidden blocked
expect_connections <<'LINES'
end-of-life-plugin internet 443 open
fixed-versions-plugin internet 443 open
kubernetes-plugin internet 443 open
end-of-life-plugin mirror 8443 blocked
LINES
expect_answer 400

step "Without the name of the proxy, every pod in its network reaches the hub"
h upgrade vardhall charts/vardhall "${values[@]}" "${inside[@]}" > /dev/null
expect_connection other-namespace hub 8080 open

step "The same without the rules, otherwise the failures prove nothing"
h upgrade vardhall charts/vardhall "${values[@]}" "${inside[@]}" "${mirror[@]}" \
  --set networkPolicies.enabled=false --set-json 'ingress.annotations={"nginx.org/client-max-body-size":"1m"}' > /dev/null
expect needed open
expect forbidden open
test "$(tools curl --silent --output /dev/null --write-out '%{http_code}' "http://${ip[hub]}:8080/")" = 400
expect_answer 413

step "Without the other plugins"
h upgrade vardhall charts/vardhall "${values[@]}" "${mirror[@]}" --set plugins.endOfLife.enabled=false,plugins.fixedVersions.enabled=false,plugins.kubernetes.enabled=false > /dev/null
hub_is_ready
k --namespace vardhall get deployments --output name | diff <(echo deployment.apps/vardhall-dependency-track-plugin) -
k --namespace vardhall get networkpolicies --output name | sort | diff <(printf 'networkpolicy.networking.k8s.io/%s\n' vardhall-dependency-track-plugin vardhall-hub) -

step "All of it works"
