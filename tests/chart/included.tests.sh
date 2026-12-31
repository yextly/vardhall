#!/usr/bin/env bash
# Installs the chart with its own PostgreSQL and Dependency-Track in a cluster, with invented data. It needs what install.tests.sh needs, and curl and jq
#   included.tests.sh          builds the images from the source
#   included.tests.sh 1.2.3    takes the published ones of that version
# KEEP_CLUSTER=true leaves the cluster for a look
set -euo pipefail

cd "$(dirname "$0")/../.."
version=${1:-}
name=vh-chart-included
. tests/chart/cluster/common.sh

v() { k --namespace vardhall "$@"; }
sql() { v exec -i vardhall-postgresql-0 --container postgresql -- psql --no-psqlrc --no-align --tuples-only --set ON_ERROR_STOP=1 --dbname "$1" --command "$2"; }
secret() { v get secret "$1" --output "jsonpath={.data.$2}" | base64 -d; }
part() { v get pods --selector "app.kubernetes.io/component=$1" --output jsonpath='{.items[-1:].metadata.name}'; }
# The arguments: a component, one of its containers, and a text that it has to say
says() {
  for _ in $(seq 120); do
    if v logs "$(part "$1")" --container "$2" 2> /dev/null > "$work/said" && grep -q -- "$3" "$work/said"; then
      grep -m 1 -- "$3" "$work/said"
      return
    fi
    sleep 2
  done
  echo "$1/$2 never said: $3"
  cat "$work/said"
  return 1
}
# The container did not start, because one before it failed
waits() { v get pod "$(part "$1")" --output jsonpath='{.status.containerStatuses[0].state}' | grep PodInitializing; }
all_ready() {
  v rollout status statefulset/vardhall-postgresql --timeout=10m
  v rollout status deployment --timeout=15m
  hub_is_ready
}
restart() {
  v delete pod "$(part "$1")" > /dev/null
  sleep 1
}
upgrade() { h upgrade vardhall charts/vardhall "${values[@]}" "$@" > /dev/null; }
# The commands of the README themselves, so it cannot differ: the block with this text
readme() {
  awk -v text="$1" '/^ *```/ { if (inside && found) { printf "%s", block; exit } inside = !inside; found = 0; block = ""; next } inside { block = block $0 "\n"; if (index($0, text)) found = 1 }' \
    charts/vardhall/README.md | sed "s/kubectl /kubectl --context kind-$name /" > "$work/readme"
  test -s "$work/readme"
  cat "$work/readme"
}
findings() { sql dtrack 'SELECT count(*) FROM "FINDINGATTRIBUTION"'; }
# From the invented server, through Dependency-Track and its plugin, to the hub. It reads them again every few minutes
shows_finding() {
  for _ in $(seq 300); do
    if tools sh -c "curl --silent --fail --cacert /authority/ca.crt --header \"Authorization: Bearer \$(cat /keys/Read)\" '$hub/api/vulnerabilities?use=Other'" 2> /dev/null | grep -o -m 1 '"vulnerability":"CVE-2026-0000","component":"pkg:nuget/Newtonsoft.Json@12.0.1"'; then
      return
    fi
    sleep 2
  done
  return 1
}

step "Every name that somebody looks up is written down"
k --namespace kube-system get configmap coredns --output json | jq '.data.Corefile |= sub("errors"; "errors\n    log")' | k apply -f - 2> /dev/null
k --namespace kube-system rollout restart deployment/coredns
k --namespace kube-system rollout status deployment/coredns
# Only names outside of the cluster
names_of() {
  local address
  address=$(v get pod "$(part "$1")" --output jsonpath='{.status.podIP}')
  k --namespace kube-system logs --selector k8s-app=kube-dns --tail=-1 | grep -F "] $address:" | grep -oE '"(A|AAAA) IN [^ ]+' | sed 's/.* //' | grep -v 'cluster\.local\.$' | sort -u
}

docker run --rm --volume "$PWD/$files/mirror/advisory.json:/GHSA-0000-0000-0000.json:ro" vardhall-tools:test \
  pwsh -NoProfile -Command 'Compress-Archive /GHSA-0000-0000-0000.json /all.zip; [Convert]::ToBase64String([IO.File]::ReadAllBytes("/all.zip"))' | base64 -d > "$work/all.zip"
k --namespace sources create configmap advisories --from-file="$work/all.zip"
k --namespace sources patch deployment mirror --patch '{"spec":{"template":{"spec":{"volumes":[{"name":"advisories","configMap":{"name":"advisories"}}],"containers":[{"name":"mirror","volumeMounts":[{"name":"advisories","mountPath":"/files/osv/NuGet"}]}]}}}}'
k --namespace sources rollout status deployment/mirror
v create configmap certificates --from-file="$work/ca.crt"
v create configmap support-dates --from-file="$files/support-dates.json"
v create configmap rules --from-file="$files/rules.json"

step "Only a host and a proxy are needed"
values=(--values tests/chart/minimal.yaml --values "$files/values.yaml" --values "$files/mirror.yaml" --values "$files/included.yaml" --set "image.tag=$version,proxyNetworks[0]=$proxy/32")
h install vardhall charts/vardhall "${values[@]}" --set-json 'dependencyTrack.settings.registries=[]' --wait --timeout 15m > /dev/null
v get pods,persistentvolumeclaims,secrets
says dependency-track registries 'NUGET/nuget-gallery'
says dependency-track registries 'Only the registries of the settings can be on'
test "$(sql dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
says dependency-track trust '1 certificates added'
says dependency-track-plugin prepare 'has its own password now'
says dependency-track-plugin prepare 'the plugin has a new key'
says dependency-track dependency-track 'Finished ecosystem NuGet: processed 1 '

step "An administrator reaches Dependency-Track"
v port-forward service/vardhall-dependency-track 18080:8080 > /dev/null &
forward=$!
track() { curl --silent --show-error --fail --retry 5 --retry-connrefused --retry-delay 1 --header "Authorization: Bearer ${session:-}" "$@"; }
login() { curl --silent --retry 5 --retry-connrefused --retry-delay 1 --output "$work/session" --write-out '%{http_code}' --data-urlencode username=admin --data-urlencode "password=$1" http://127.0.0.1:18080/api/v1/user/login; }
test "$(login admin)" = 401
test "$(login "$(secret vardhall-dependency-track administrator-password)")" = 200
session=$(cat "$work/session")
track http://127.0.0.1:18080/api/v1/configProperty | jq -e '.[] | select(.groupName == "telemetry" and .propertyName == "submission.enabled") | .propertyValue == "false"'
# An own registry. Nobody has this name, and Dependency-Track asks for it when it wants to know something about a package
track --request PUT --header 'Content-Type: application/json' http://127.0.0.1:18080/api/v1/repository \
  --data '{"type":"NUGET","identifier":"invented","url":"https://registry.example.com/invented","enabled":true,"internal":false,"authenticationRequired":false}'
kill "$forward"
upgrade
all_ready

step "The first visit, and an upload with a finding"
link=$(v exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin | grep '^link#')
tools pwsh -NoProfile /compose/visit.ps1 -Hub "$hub" -Link "$link" -Address "$(k --namespace sources get pods --selector app=tools --output jsonpath='{.items[0].status.podIP}')"
upload() { tools sh -c "VARDHALL_HUB_KEY=\$(cat /keys/Upload) vardhall upload --sbom $1.cdx.json --name registry.example.com/web/shop-cart --version $2 --latest --hub $hub"; }
upload shop-cart-3.1.0 3.1.0

step "No public registry is asked, and the own one is"
asks() {
  for _ in $(seq 60); do
    names_of dependency-track > "$work/names" || true
    if grep -qx 'registry\.example\.com\.' "$work/names"; then
      break
    fi
    sleep 2
  done
  cat "$work/names"
  grep -qx 'registry\.example\.com\.' "$work/names"
  # The lists of vulnerabilities, which do not say anything about a package. Computers of a cloud add the name of their network
  if grep -vE '^(registry\.example\.com|nvd\.nist\.gov|epss\.empiricalsecurity\.com|www\.cisa\.gov|raw\.githubusercontent\.com)\.' "$work/names"; then
    return 1
  fi
}
asks

step "A registry that is on, as after an update"
sql dtrack "UPDATE \"REPOSITORY\" SET \"ENABLED\" = true WHERE \"IDENTIFIER\" IN ('nuget-gallery', 'npm-public-registry')"
restart dependency-track
says dependency-track registries 'NUGET/nuget-gallery'
if grep invented "$work/said"; then exit 1; fi
all_ready
test "$(sql dtrack 'SELECT "IDENTIFIER" FROM "REPOSITORY" WHERE "ENABLED"')" = invented
# The version before has the finding
upload shop-cart-3.2.0 3.2.0
asks
shows_finding

step "Dependency-Track does not start when the registries cannot be switched off"
closed() {
  restart dependency-track
  says dependency-track registries "$1"
  waits dependency-track
}
sql dtrack 'ALTER TABLE "REPOSITORY" RENAME COLUMN "ENABLED" TO "ACTIVE"'
closed 'could not be switched off. The table REPOSITORY could not be changed'
grep 'column "ENABLED" does not exist' "$work/said"
# At once, because the container tries again by itself
sql dtrack 'ALTER TABLE "REPOSITORY" RENAME COLUMN "ACTIVE" TO "ENABLED";
  UPDATE "REPOSITORY" SET "ENABLED" = true WHERE "IDENTIFIER" = $$nuget-gallery$$;
  CREATE FUNCTION keep() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;
  CREATE TRIGGER keep BEFORE UPDATE ON "REPOSITORY" FOR EACH ROW EXECUTE FUNCTION keep()'
closed 'some of them are still on: t|1'
sql dtrack 'DROP FUNCTION keep() CASCADE'
restart dependency-track
all_ready

step "The plugin starts again, and its preparation too"
secrets() { v get secrets --selector app.kubernetes.io/name=vardhall --output json | jq -S '[.items[] | {name: .metadata.name, data}]'; }
secrets > "$work/secrets"
test "$(jq length "$work/secrets")" = 3
restart dependency-track-plugin
v wait --for=jsonpath='{.status.phase}'=Pending --timeout=1m "pod/$(part dependency-track-plugin)" || true
# Halfway
v delete pod "$(part dependency-track-plugin)" --grace-period=0 --force 2> /dev/null
all_ready
if v logs "$(part dependency-track-plugin)" --container prepare | grep 'its own password now'; then exit 1; fi
# Only the last key is left. It started at least three times
sql dtrack 'SELECT count(*) FROM "APIKEY"' | tee "$work/keys"
test "$(cat "$work/keys")" = 1

step "An update changes neither the Secrets nor the pods"
# Without those of before that are still stopping. They go away by themselves
pods() { v get pods --output json | jq -r '.items[] | select(.metadata.deletionTimestamp == null) | .metadata.uid' | sort; }
pods > "$work/before"
upgrade
sleep 5
pods | diff "$work/before" -
secrets | diff "$work/secrets" -

step "More space"
k patch storageclass standard --patch '{"allowVolumeExpansion":true}'
size() { v get persistentvolumeclaim "$1" --output jsonpath='{.spec.resources.requests.storage}'; }
upgrade --set dependencyTrack.storage.size=11Gi
test "$(size vardhall-dependency-track)" = 11Gi
grow() { v get persistentvolumeclaim "$1" --output json | jq --arg size "$2" '.spec.resources.requests.storage = $size' | v replace -f -; }
grow vardhall-dependency-track 12Gi
if upgrade --set dependencyTrack.storage.size=11Gi 2> "$work/error"; then exit 1; fi
tail -3 "$work/error"
grow data-vardhall-postgresql-0 21Gi
values+=(--set dependencyTrack.storage.size=12Gi)
upgrade
test "$(size vardhall-dependency-track) $(size data-vardhall-postgresql-0)" = '12Gi 21Gi'
pods | diff "$work/before" -

step "A missing Secret stops the update"
for one in vardhall-postgresql vardhall-dependency-track vardhall-plugin-key; do
  v get secret "$one" --output json | jq 'del(.metadata.uid, .metadata.resourceVersion, .metadata.creationTimestamp)' > "$work/$one.json"
  v delete secret "$one" > /dev/null
  if upgrade 2> "$work/error"; then exit 1; fi
  grep -o "The Secret $one is missing, but it belongs to: .*" "$work/error"
  if v get secret "$one" 2> /dev/null; then exit 1; fi
  v create -f "$work/$one.json" > /dev/null
done
upgrade
pods | diff "$work/before" -

step "A changed Secret has a message that names it"
change() { v patch secret "$1" --patch "{\"stringData\":{\"$2\":\"$3\"}}" > /dev/null; }
change vardhall-dependency-track administrator-password another-password
restart dependency-track-plugin
says dependency-track-plugin prepare 'is not prepared, so the plugin does not start'
change vardhall-dependency-track secret-store-key "$(openssl rand -base64 32)"
restart dependency-track
says dependency-track dependency-track 'KEK keyset mismatch'
change vardhall-postgresql dependency-track-password another-password
restart dependency-track
says dependency-track tables 'password authentication failed for user "dtrack"'
change vardhall-postgresql vardhall-password another-password
restart hub
says hub setup 'The database cannot be used'
for one in vardhall-postgresql vardhall-dependency-track; do
  v replace -f "$work/$one.json" > /dev/null
done
restart dependency-track
restart dependency-track-plugin
restart hub
all_ready

step "Uninstall and install again"
h uninstall vardhall --wait
v get persistentvolumeclaims,secrets
h install vardhall charts/vardhall "${values[@]}" --wait --timeout 15m > /dev/null
secrets | diff "$work/secrets" -
test "$(findings)" = 1
shows_finding

step "Backup and restore, with the commands of the README"
readme 'pg_dump' > "$work/backup.sh"
(cd "$work" && bash backup.sh)
backup=$(cd "$work" && ls -d vardhall-20*)
# It stops at the first error, and does not touch an earlier backup
sed 's/^folder=.*/folder=failed/; s/pg_dump --format custom/pg_dump --format invented/' "$work/backup.sh" > "$work/failed-backup.sh"
if (cd "$work" && bash failed-backup.sh > said 2>&1); then exit 1; fi
if grep 'is complete' "$work/said" || [ -e "$work/failed" ] || [ -e "$work/failed.partial/dtrack.dump" ]; then exit 1; fi
readme 'tables-now.txt' | sed "s/^folder=.*/folder=$backup/" > "$work/compare.sh"
(cd "$work" && bash compare.sh) | grep 'The tables are the same'
sql vardhall "INSERT INTO \"__EFMigrationsHistory\" VALUES ('99999999999999_Invented', '1')"
if (cd "$work" && bash compare.sh); then exit 1; fi
sql vardhall "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '99999999999999_Invented'"
# What is not complete is refused before anything stops or is deleted
readme 'dropdb --force' | sed "s/^folder=.*/folder=$backup/" > "$work/restore.sh"
pods > "$work/before-refused"
for one in vardhall dtrack; do
  cp -r "$work/$backup" "$work/without-$one"
  rm "$work/without-$one/$one.dump"
  cp -r "$work/$backup" "$work/empty-$one"
  : > "$work/empty-$one/$one.dump"
  cp -r "$work/$backup" "$work/cut-$one"
  head -c -1 "$work/$backup/$one.dump" > "$work/cut-$one/$one.dump"
done
for refused in failed.partial {without,empty,cut}-{vardhall,dtrack}; do
  sed "s/^folder=.*/folder=$refused/" "$work/restore.sh" > "$work/refused.sh"
  if (cd "$work" && bash refused.sh); then exit 1; fi
done
test "$(v get statefulset vardhall-hub --output jsonpath='{.spec.replicas}')" = 1
test "$(findings) $(sql vardhall 'SELECT count(*) FROM accounts')" = '1 1'
pods | diff "$work/before-refused" -
h uninstall vardhall --wait
v delete persistentvolumeclaims data-vardhall-postgresql-0 vardhall-dependency-track
v delete secrets vardhall-postgresql vardhall-dependency-track vardhall-plugin-key
v create -f "$work/$backup/secrets.yaml"
h install vardhall charts/vardhall "${values[@]}" > /dev/null
v rollout status statefulset/vardhall-postgresql
# The registry of the settings is not there yet
says dependency-track-plugin prepare 'has no registry NUGET/invented'
test "$(findings)" = 0
(cd "$work" && bash restore.sh)
all_ready
test "$(findings)" = 1
shows_finding
secrets | diff "$work/secrets" -

step "Who can connect to whom"
add_probes hub postgresql dependency-track dependency-track-plugin kubernetes-plugin
ip[internet]=$internet
ip[database]=$(k --namespace sources get pods --selector app=database --output jsonpath='{.items[0].status.podIP}')
expect_connections <<'LINES'
hub postgresql 5432 open
dependency-track postgresql 5432 open
dependency-track-plugin dependency-track 8080 open
LINES
cat > "$work/forbidden" <<'LINES'
hub dependency-track 8080
hub dependency-track 9000
kubernetes-plugin dependency-track 8080
kubernetes-plugin postgresql 5432
dependency-track-plugin postgresql 5432
dependency-track-plugin dependency-track 9000
other-namespace postgresql 5432
other-namespace dependency-track 8080
other-namespace dependency-track 9000
hub database 5432
dependency-track database 5432
dependency-track hub 8080
dependency-track kubernetes-plugin 8080
dependency-track internet 80
postgresql hub 8080
postgresql dependency-track 8080
postgresql internet 80
postgresql internet 443
LINES
sed 's/$/ blocked/' "$work/forbidden" | expect_connections
# The same without the rules, otherwise the failures prove nothing
upgrade --set networkPolicies.enabled=false
sed 's/$/ open/' "$work/forbidden" | expect_connections
upgrade

step "All Secrets are lost, with the commands of the README"
v delete secrets vardhall-postgresql vardhall-dependency-track vardhall-plugin-key
readme 'create secret generic my-postgresql' > "$work/new-secrets.sh"
bash -e "$work/new-secrets.sh"
values+=(--set postgresql.existingSecret=my-postgresql,dependencyTrack.existingSecret=my-dependency-track,pluginKey.existingSecret=my-plugin-key)
upgrade
readme 'value() {' > "$work/recovery.sh"
bash -e "$work/recovery.sh"
sleep 5
all_ready
# The backup has the data of the lost Secrets. The extension is there when somebody stopped the commands halfway
(cd "$work" && bash restore.sh)
says dependency-track dependency-track 'KEK keyset mismatch'
sql dtrack 'CREATE EXTENSION pgcrypto'
bash -e "$work/recovery.sh"
sleep 5
all_ready
test "$(findings)" = 1
shows_finding

step "A Dependency-Track of your own, and the included PostgreSQL"
k --namespace sources apply -f "$files/dependency-track.yaml"
k --namespace sources rollout status deployment/dependency-track --timeout=10m
tools pwsh -NoProfile /compose/prepare.ps1
tools cat /keys/dependency-track.env | sed 's/^[^=]*=//' > "$work/reading-key"
v create secret generic own-dependency-track --from-file="$work/reading-key"
upgrade --set dependencyTrack.install=false,dependencyTrack.existingSecret=own-dependency-track,dependencyTrack.address=http://dependency-track.sources:8080 \
  --set-json 'networkPolicies.dependencyTrack=[{"to":[{"namespaceSelector":{}}],"ports":[{"port":8080}]}]'
all_ready
v get deployments,persistentvolumeclaims
if v get deployment vardhall-dependency-track 2> /dev/null; then exit 1; fi
# With the data from before the switch, and as when it was like this from the start: the database is there without tables
own() {
  (cd "$work" && sed "s/^folder=.*/folder=$2/; s/secrets vardhall-postgresql vardhall-dependency-track vardhall-plugin-key/secrets my-postgresql own-dependency-track my-plugin-key/" "$1.sh" > own.sh && bash own.sh)
}
own backup own-before
v exec vardhall-postgresql-0 --container postgresql -- dropdb --force dtrack
v exec vardhall-postgresql-0 --container postgresql -- createdb --owner dtrack dtrack
own backup own-empty
own compare own-empty | grep 'The tables are the same'
sql vardhall 'UPDATE accounts SET "UserName" = $$changed$$'
for one in own-empty own-before; do
  own restore "$one"
  all_ready
  test "$(sql vardhall 'SELECT "UserName" FROM accounts')" = admin
done

step "And back, with the data of before"
upgrade
all_ready
test "$(findings)" = 1

step "A PostgreSQL of your own, and the included Dependency-Track"
echo 'Host=database-of-vardhall.sources;Database=vardhall;Username=vardhall;Password=vardhall;SSL Mode=VerifyFull' > "$work/connection"
k --namespace sources expose deployment database --name database-of-vardhall --port 5432
v create secret generic own-postgresql --from-file="$work/connection" --from-literal=dependency-track-url='jdbc:postgresql://database-of-vardhall.sources:5432/dtrack?sslmode=verify-full&sslrootcert=/certificates/ca.crt&currentSchema=public&ApplicationName=dependency-track&socketTimeout=600' \
  --from-literal=dependency-track-username=dtrack --from-literal=dependency-track-password=dtrack
# The other test used this database for the other Dependency-Track
k --namespace sources delete deployment dependency-track
k --namespace sources exec deployment/database -- psql -U postgres -c 'DROP DATABASE dtrack WITH (FORCE)' -c 'CREATE DATABASE dtrack OWNER dtrack'
# Its new database does not have the own registry
upgrade --set postgresql.install=false,postgresql.existingSecret=own-postgresql --set-json 'dependencyTrack.settings.registries=[]'
v rollout status deployment --timeout=15m
hub_is_ready
if v get statefulset vardhall-postgresql 2> /dev/null; then exit 1; fi
v get persistentvolumeclaim data-vardhall-postgresql-0
says dependency-track-plugin prepare 'has its own password now'
says dependency-track registries 'NUGET/nuget-gallery'

step "All of it works"
