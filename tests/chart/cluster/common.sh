# The cluster of an install test, and what both tests need in it. The caller has set "name" and "version"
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
# The name of the hub, for the tools
address=$(k --namespace ingress get services --output jsonpath='{.items[0].spec.clusterIP}')
tools sh -c "echo '$address vardhall.example.com' >> /etc/hosts"
hub=https://vardhall.example.com

declare -A pod ip
echo '{"securityContext":{"runAsUser":1654}}' > "$work/probe.json"
# The images have no tool for this, so a second container in the same pod asks. The rules are for the whole pod
add_probes() {
  local part
  for part in "$@"; do
    read -r "pod[$part]" "ip[$part]" <<< "$(k --namespace vardhall get pods --selector "app.kubernetes.io/component=$part" --output jsonpath='{.items[0].metadata.name} {.items[0].status.podIP}')"
    k --namespace vardhall debug "pod/${pod[$part]}" --image vardhall-tools:test --container probe --profile restricted --custom "$work/probe.json" -- sh -c 'trap exit TERM; sleep infinity & wait'
  done
}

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
