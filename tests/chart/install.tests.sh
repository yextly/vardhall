#!/usr/bin/env bash
# Installs the chart in a cluster of its own, with a real PostgreSQL, a real Dependency-Track and invented data. It needs docker, kind, kubectl, helm and openssl
#   install.tests.sh          builds the images from the source
#   install.tests.sh 1.2.3    takes the published ones of that version
# KEEP_CLUSTER=true leaves the cluster for a look
set -euo pipefail

cd "$(dirname "$0")/../.."
version=${1:-}
name=vh-chart-test
files=tests/chart/cluster
work=$(mktemp -d)
# Never the clusters of the user
export KUBECONFIG=$work/kubeconfig

k() { kubectl --context "kind-$name" "$@"; }
h() { helm --kube-context "kind-$name" --namespace vardhall "$@"; }
tools() { k --namespace sources exec -i deployment/tools -- "$@"; }
step() { printf '\n== %s  %s\n' "$(date -u +%T)" "$1"; }
retry() { "$@" || { sleep 10; "$@"; } || { sleep 30; "$@"; }; }
hub_is_ready() { k --namespace vardhall rollout status statefulset/vardhall-hub --timeout=10m; }
hub_id() { k --namespace vardhall get pod vardhall-hub-0 --output jsonpath='{.metadata.uid}'; }

# For the size of the computer that runs this
resources() {
  step "$1"
  # Git Bash does not have it
  free -m 2> /dev/null || true
  df -h . || true
}

created=false
finish() {
  local status=$?
  resources "Memory and disk at the end"
  if [ "$status" -ne 0 ] && [ "$created" = true ]; then
    step "Failed. What the cluster says"
    k get pods --all-namespaces || true
    k --namespace vardhall get events --sort-by=.lastTimestamp | tail -30 || true
    k --namespace vardhall logs --selector app.kubernetes.io/instance=vardhall --all-containers --prefix --tail=30 || true
  fi
  if [ "$created" = true ] && [ "${KEEP_CLUSTER:-}" = true ]; then
    echo "The cluster stays. KUBECONFIG=$KUBECONFIG"
  else
    if [ "$created" = true ]; then
      kind delete cluster --name "$name" || true
    fi
    rm -rf "$work"
  fi
  exit "$status"
}
trap finish EXIT
resources "Memory and disk at the start"

clusters=$(kind get clusters)
if grep -qx "$name" <<< "$clusters"; then
  echo "The cluster $name exists already. Delete it first: kind delete cluster --name $name"
  exit 1
fi

step "Images and cluster"
retry docker build --quiet -t vardhall-tools:test -f compose/Dockerfile . &
builds=($!)
images=(vardhall-tools:test)
if [ -z "$version" ]; then
  # The version of the chart in the source
  version=0.0.0-dev
  for plugin in Hub:hub DependencyTrackPlugin:dependency-track-plugin EndOfLifePlugin:end-of-life-plugin FixedVersionsPlugin:fixed-versions-plugin KubernetesPlugin:kubernetes-plugin; do
    retry docker build --quiet -t "yextly/vardhall-${plugin#*:}:$version" -f "src/${plugin%:*}/Dockerfile" . &
    builds+=($!)
    images+=("yextly/vardhall-${plugin#*:}:$version")
  done
fi

node=kindest/node:v1.37.0@sha256:a1ed56cfb0e7b93589bdf97c8cd566405a265939e3620fc4f5de89adff580ae5
retry docker pull --quiet "$node"
created=true
kind create cluster --name "$name" --wait 2m --image "$node"
for build in "${builds[@]}"; do
  wait "$build"
done
kind load docker-image --name "$name" "${images[@]}"
for namespace in sources vardhall ingress; do
  k create namespace "$namespace"
done
k label namespace vardhall pod-security.kubernetes.io/enforce=restricted

step "What the installation needs"
cat > "$work/openssl.cnf" <<'CNF'
[req]
distinguished_name = name
prompt = no
[name]
CN = Invented authority
[authority]
basicConstraints = critical, CA:true
keyUsage = critical, keyCertSign
subjectKeyIdentifier = hash
[server]
subjectAltName = DNS:mirror.sources, DNS:database-of-vardhall.sources, DNS:vardhall.example.com
extendedKeyUsage = serverAuth
CNF
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -config "$work/openssl.cnf" -extensions authority -keyout "$work/ca.key" -out "$work/ca.crt" 2> /dev/null
openssl req -newkey rsa:2048 -nodes -config "$work/openssl.cnf" -keyout "$work/tls.key" -out "$work/tls.csr" 2> /dev/null
openssl x509 -req -days 2 -in "$work/tls.csr" -CA "$work/ca.crt" -CAkey "$work/ca.key" -CAcreateserial -extfile "$work/openssl.cnf" -extensions server -out "$work/tls.crt" 2> /dev/null

k --namespace sources create secret tls tls --cert "$work/tls.crt" --key "$work/tls.key"
k --namespace sources create configmap authority --from-file="$work/ca.crt"
k --namespace sources create configmap databases --from-file=compose/databases.sql
k --namespace sources create configmap mirror --from-file="$files/mirror"
k --namespace sources create configmap examples --from-file=compose/examples
k --namespace sources create configmap scripts --from-file=compose/prepare.ps1 --from-file=config/dependency-track.json --from-file="$files/visit.ps1"
k --namespace sources apply -f "$files/sources.yaml"
k --namespace sources wait --for=condition=Available --timeout=5m deployment --all

step "No internet access"
# The same request has to work before, otherwise its failure proves nothing
reach() { tools curl --silent --max-time 10 --output /dev/null --write-out '%{remote_ip}\n' "$@" http://example.com; }
internet=$(retry reach | tail -1)
k --namespace sources apply -f "$files/offline.yaml"
# 28 is the time limit: nothing answered. The rule needs a moment, and another error proves nothing
for _ in $(seq 10); do
  code=0
  reach --resolve "example.com:80:$internet" || code=$?
  if [ "$code" -eq 28 ]; then
    break
  fi
  sleep 2
done
if [ "$code" -ne 28 ]; then
  echo "curl ended with $code and not with 28. The internet could be reached, so Dependency-Track must not start"
  exit 1
fi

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

# A controller that is maintained. The chart does not depend on it
step "Ingress controller"
retry helm pull oci://ghcr.io/nginx/charts/nginx-ingress --version 2.9.2 --destination "$work"
echo "aaea9aebc0a5ae9449a3d9961c78f75b943448103c053547e7f7dd9621b61688  $work/nginx-ingress-2.9.2.tgz" | sha256sum --check --strict
helm --kube-context "kind-$name" --namespace ingress install ingress "$work/nginx-ingress-2.9.2.tgz" --skip-crds \
  --set controller.image.digest=sha256:5046c5cee00a3e97eac2b402307a763f48f031663bb144c29c92a6a8fa7b81e3 \
  --set controller.enableCustomResources=false,controller.telemetryReporting.enable=false,controller.service.type=ClusterIP,controller.service.externalTrafficPolicy= > /dev/null
k --namespace ingress rollout status deployment --timeout=10m
proxy=$(k --namespace ingress get pods --output jsonpath='{.items[0].status.podIP}')
k --namespace vardhall create secret tls vardhall-tls --cert "$work/tls.crt" --key "$work/tls.key"

step "Without its database, the hub does not start"
values=(--values tests/chart/minimal.yaml --values "$files/values.yaml" --set "image.tag=$version,proxyNetworks[0]=$proxy/32")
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
address=$(k --namespace ingress get services --output jsonpath='{.items[0].spec.clusterIP}')
tools sh -c "echo '$address vardhall.example.com' >> /etc/hosts"
hub=https://vardhall.example.com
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
declare -A pod ip
echo '{"securityContext":{"runAsUser":1654}}' > "$work/probe.json"
for part in hub "${plugins[@]}"; do
  read -r "pod[$part]" "ip[$part]" <<< "$(k --namespace vardhall get pods --selector "app.kubernetes.io/component=$part" --output jsonpath='{.items[0].metadata.name} {.items[0].status.podIP}')"
  # The images have no shell, so a second container in the same pod asks. The rules are for the whole pod
  k --namespace vardhall debug "pod/${pod[$part]}" --image vardhall-tools:test --container probe --profile restricted --custom "$work/probe.json" -- sh -c 'trap exit TERM; sleep infinity & wait'
done
for app in database mirror dependency-track; do
  ip[$app]=$(k --namespace sources get pods --selector "app=$app" --output jsonpath='{.items[0].status.podIP}')
done
ip[dns]=$(k --namespace kube-system get pods --selector k8s-app=kube-dns --output jsonpath='{.items[0].status.podIP}')
ip[proxy]=$proxy
ip[kubernetes]=$(k --namespace default get service kubernetes --output jsonpath='{.spec.clusterIP}')
ip[internet]=$internet

# Prints "open" when somebody answers, and "blocked" when nobody does in time. Everything else is no answer to the question
connect() {
  local command=(timeout 4 bash -c ": < /dev/tcp/${ip[$2]}/$3") code=0
  if [ "$1" = other-namespace ]; then
    tools "${command[@]}" < /dev/null > /dev/null 2>&1 || code=$?
  else
    k --namespace vardhall exec "${pod[$1]}" --container probe -- "${command[@]}" > /dev/null 2>&1 || code=$?
  fi
  case $code in
    0) echo open ;;
    124) echo blocked ;;
    *) echo "error $code" ;;
  esac
}
# From, to, port and what is expected. A new rule needs a moment
expect_connection() {
  local result
  for _ in $(seq 10); do
    result=$(connect "$1" "$2" "$3")
    if [ "$result" = "$4" ]; then
      echo "$1 -> $2:$3 $result"
      return
    fi
    sleep 2
  done
  echo "FAILED: $1 -> $2:$3 is $result, not $4"
  return 1
}
# Reads lines of the same four words, and asks all at once
expect_connections() {
  local checks=() check from to port expected
  while read -r from to port expected; do
    expect_connection "$from" "$to" "$port" "$expected" < /dev/null &
    checks+=($!)
  done
  for check in "${checks[@]}"; do
    wait "$check"
  done
}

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
