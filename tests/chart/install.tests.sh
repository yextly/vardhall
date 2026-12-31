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

created=false
finish() {
  local status=$?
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
for namespace in sources vardhall; do
  k create namespace "$namespace"
done
k --namespace vardhall apply -f "$files/offline.yaml"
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
subjectAltName = DNS:mirror.sources, DNS:database-of-vardhall.sources
extendedKeyUsage = serverAuth
CNF
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -config "$work/openssl.cnf" -extensions authority -keyout "$work/ca.key" -out "$work/ca.crt" 2> /dev/null
openssl req -newkey rsa:2048 -nodes -config "$work/openssl.cnf" -keyout "$work/tls.key" -out "$work/tls.csr" 2> /dev/null
openssl x509 -req -days 2 -in "$work/tls.csr" -CA "$work/ca.crt" -CAkey "$work/ca.key" -CAcreateserial -extfile "$work/openssl.cnf" -extensions server -out "$work/tls.crt" 2> /dev/null

k --namespace sources create secret tls tls --cert "$work/tls.crt" --key "$work/tls.key"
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

step "Without its database, the hub does not start"
values=(--values tests/chart/minimal.yaml --values "$files/values.yaml" --set "image.tag=$version")
h install vardhall charts/vardhall "${values[@]}"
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
address=$(k --namespace vardhall get service vardhall-hub --output jsonpath='{.spec.clusterIP}')
tools sh -c "echo '$address vardhall.example.com' >> /etc/hosts"
hub=http://vardhall.example.com:8080
link=$(k --namespace vardhall exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin | grep '^link#')
tools pwsh -NoProfile /compose/visit.ps1 -Hub "$hub" -Link "$link"
test "$(tools curl --silent --output /dev/null --write-out '%{http_code}' "http://$address:8080/")" = 400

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
h upgrade vardhall charts/vardhall "${values[@]}" > /dev/null
sleep 5
pods | diff "$work/before" -

step "Never two hubs: an update, a broken one, back to the one before, and a deleted pod"
# What runs on the node, because a pod that ends still counts
docker exec "$name-control-plane" sh -c 'while [ ! -e /stop ]; do crictl ps --quiet --name "^(setup|hub)$" | wc -l; sleep 0.2; done' > "$work/hubs" &
watch=$!
h upgrade vardhall charts/vardhall "${values[@]}" --set hub.auditDays=30 > /dev/null
hub_is_ready
updated=$(hub_id)
h upgrade vardhall charts/vardhall "${values[@]}" --set hub.rules.configMap=missing > /dev/null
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
  tools sh -c "curl --silent --fail --header \"Authorization: Bearer \$(cat /keys/Read)\" '$hub/api/support?use=Newest'" > "$work/support.json" || true
  if grep -q '2032-04-30' "$work/support.json"; then
    break
  fi
  sleep 2
done
grep -o '"lastDay":"2032-04-30"' "$work/support.json"

step "Without the other plugins"
h upgrade vardhall charts/vardhall "${values[@]}" --set plugins.endOfLife.enabled=false,plugins.fixedVersions.enabled=false,plugins.kubernetes.enabled=false > /dev/null
hub_is_ready
k --namespace vardhall get deployments --output name | diff <(echo deployment.apps/vardhall-dependency-track-plugin) -

step "All of it works"
