#!/usr/bin/env bash
# Publishes two invented versions of the chart in a registry of its own, with the scripts of the release. Installs the first one from there, and updates to
# the second one. It needs what install.tests.sh needs, and curl and jq. KEEP_CLUSTER=true leaves the cluster for a look
set -euo pipefail

cd "$(dirname "$0")/../.."
version=
name=vh-chart-publish
. tests/chart/cluster/common.sh
trap 'code=$?; docker rm --force "$name-registry" > /dev/null 2>&1 || true; set +e; (exit "$code"); finish' EXIT

v() { k --namespace vardhall "$@"; }
all_ready() {
  v rollout status statefulset/vardhall-postgresql --timeout=10m
  v rollout status deployment --timeout=15m
  hub_is_ready
}
# Without those of before that are still stopping. They go away by themselves
running() { v get pods --output json | jq -r ".items[] | select(.metadata.deletionTimestamp == null) | $1"; }
runs() {
  test "$(running '.spec.containers[].image' | grep yextly/ | sort -u | sed 's/.*://' | sort -u)" = "$1"
  h list --output json | jq -e --arg version "$1" '.[0] | .chart == "vardhall-\($version)" and .app_version == $version'
}
pods() { running .metadata.uid | sort; }

first=98.7.5
second=98.7.6

step "Publish two versions"
docker run --detach --name "$name-registry" --publish 127.0.0.1::5000 registry:3.1.5@sha256:b16f50434f3fc0f545c4b340b166b0d80f229c027859729bff1407396d006586 > /dev/null
registry=$(docker port "$name-registry" 5000/tcp | head -1)
curl --silent --fail --retry 10 --retry-all-errors --retry-delay 1 "http://$registry/v2/" > /dev/null
repository=contoso/charts/vardhall
chart=oci://$registry/$repository
push() { bash scripts/push-chart.sh "http://$registry" "$repository" "$1" "$2"; }
for one in "$first" "$second"; do
  bash scripts/package-chart.sh "$one" "$work/$one"
  push "$one" "$work/$one/vardhall-$one.tgz"
  for image in "${images[@]:1}"; do
    docker tag "$image" "${image%:*}:$one"
    published+=("${image%:*}:$one")
  done
done
kind load docker-image --name "$name" "${published[@]}"

step "A published version is not replaced"
push "$first" "$work/$first/vardhall-$first.tgz"
digest() { curl --silent --fail --head --header 'Accept: application/vnd.oci.image.manifest.v1+json' "http://$registry/v2/$repository/manifests/$first" | tr -d '\r' | sed -n 's/^docker-content-digest: //Ip'; }
before=$(digest)
test -n "$before"
cp -r charts "$work/charts"
echo '# Another file' >> "$work/charts/vardhall/values.yaml"
helm package "$work/charts/vardhall" --version "$first" --app-version "$first" --destination "$work/other" > /dev/null
if push "$first" "$work/other/vardhall-$first.tgz" > "$work/refused" 2>&1; then exit 1; fi
grep 'is another file. It stays as it is' "$work/refused"
if push "$second" "$work/$first/vardhall-$first.tgz"; then exit 1; fi
test "$(digest)" = "$before"
if helm pull "$chart" --version 98.7.7 --plain-http --destination "$work" 2> "$work/refused"; then exit 1; fi

step "Install the first one, without the source"
v create configmap certificates --from-file="$work/ca.crt"
v create configmap support-dates --from-file="$files/support-dates.json"
v create configmap rules --from-file="$files/rules.json"
values=(--values tests/chart/minimal.yaml --values "$files/values.yaml" --values "$files/mirror.yaml" --values "$files/included.yaml"
  --set "proxyNetworks[0]=$proxy/32" --set-json 'dependencyTrack.settings.registries=[]')
h install vardhall "$chart" --version "$first" --plain-http "${values[@]}" --wait --timeout 15m > /dev/null
runs "$first"
link=$(v exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin | grep '^link#')
tools pwsh -NoProfile /compose/visit.ps1 -Hub "$hub" -Link "$link" -Address "$(k --namespace sources get pods --selector app=tools --output jsonpath='{.items[0].status.podIP}')"
tools sh -c "VARDHALL_HUB_KEY=\$(cat /keys/Upload) vardhall upload --sbom shop-1.5.0.cdx.json --name registry.example.com/web/shop --version 1.5.0 --latest --hub $hub"
# The account, the key that it made, and the upload. The hub reads the uploads again every few minutes
data() {
  local shop=
  for _ in $(seq 200); do
    tools sh -c "curl --silent --fail --cacert /authority/ca.crt --header \"Authorization: Bearer \$(cat /keys/Read)\" '$hub/api/search?q=web/shop'" > "$work/found" || true
    if grep -q 'registry.example.com/web/shop' "$work/found"; then
      shop=found
      break
    fi
    sleep 2
  done
  echo "shop $shop"
  v exec vardhall-postgresql-0 --container postgresql -- psql --no-align --tuples-only --dbname vardhall --command 'SELECT count(*) FROM accounts'
  v exec vardhall-postgresql-0 --container postgresql -- psql --no-align --tuples-only --dbname dtrack --command 'SELECT count(*) FROM "PROJECT"'
}
data | tee "$work/data"
grep -qx "shop found" "$work/data"

step "Only the version is changed"
update() { h upgrade vardhall "$chart" --version "$second" --plain-http --reset-then-reuse-values > /dev/null; }
update
all_ready
runs "$second"
data | diff "$work/data" -

step "The same again changes nothing"
pods > "$work/before"
update
sleep 5
pods | diff "$work/before" -

step "Back to the first one"
h rollback vardhall 1
all_ready
runs "$first"
data | diff "$work/data" -

step "All of it works"
