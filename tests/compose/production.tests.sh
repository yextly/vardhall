#!/usr/bin/env bash
# Installs compose/production with invented data, makes a backup, and restores it in an empty place. It needs docker, openssl, curl and jq,
# and the ports 80, 443 and 18443 to 18448
#   production.tests.sh          builds the images from the source
#   production.tests.sh 1.2.3    takes the published ones of that version
# KEEP=true leaves everything for a look
set -euo pipefail

cd "$(dirname "$0")/../.."
source=$PWD
version=${1:-}
work=$(mktemp -d)
one=vh-compose-one
two=vh-compose-two
three=vh-compose-three
helpers=(vh-compose-mirror vh-compose-acme vh-compose-tools vh-compose-listener vh-compose-postgresql vh-compose-dependency-track vh-compose-other-proxy)
bridges=(vh-compose-delivered vh-compose-plain vh-compose-other)
wiki=docs/wiki/One-server.md
nginx=docker.io/library/nginx:1.30.9-alpine@sha256:83cc137be6094da4a311e2882a048eb15d463ff06250f4c05dd611d27468bdce

step() { printf '\n== %s  %s\n' "$(date -u +%T)" "$1"; }
fail() {
  echo "FAILED: $1"
  exit 1
}
retry() { "$@" || { sleep 10; "$@"; } || { sleep 30; "$@"; }; }
tools() { docker exec -i vh-compose-tools "$@"; }

remove() {
  docker rm --force --volumes "${helpers[@]}" > /dev/null 2>&1 || true
  docker network rm "${bridges[@]}" > /dev/null 2>&1 || true
  local project
  for project in "$one" "$two" "$three"; do
    docker ps --all --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker rm --force --volumes > /dev/null
    docker network ls --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker network rm > /dev/null
    docker volume ls --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker volume rm > /dev/null
  done
}
finish() {
  local status=$?
  if [ "$status" -ne 0 ]; then
    step "Failed. What the parts say"
    docker ps --all --format 'table {{.Names}}\t{{.Status}}\t{{.Ports}}' || true
    # Only root sees the programs of others
    sudo -n ss -ltnp || ss -ltnp || true
    for name in $(docker ps --all --filter name=vh-compose- --format '{{.Names}}'); do
      echo "-- $name"
      docker logs --tail 5 "$name" 2>&1 | cut -c 1-400 || true
    done
  fi
  if [ "${KEEP:-}" = true ]; then
    echo "Everything stays, in $work"
  else
    remove
    rm -rf "$work"
  fi
  exit "$status"
}
trap finish EXIT
remove

step "Images"
builds=()
retry docker build --quiet -t vardhall-tools:compose-test -f compose/Dockerfile . &
builds+=($!)
if [ -z "$version" ]; then
  version=0.0.0-compose-test
  for part in Hub:hub DependencyTrackPlugin:dependency-track-plugin EndOfLifePlugin:end-of-life-plugin FixedVersionsPlugin:fixed-versions-plugin KubernetesPlugin:kubernetes-plugin; do
    retry docker build --quiet -t "yextly/vardhall-${part#*:}:$version" -f "src/${part%:*}/Dockerfile" . &
    builds+=($!)
  done
fi
for build in "${builds[@]}"; do
  wait "$build"
done

step "Certificates, and copies of the public sources"
# The name, and the file that gets it
certificate() {
  openssl req -newkey rsa:2048 -nodes -subj "/CN=$1" -keyout "$work/$2.key" -out "$work/$2.csr" 2> /dev/null
  openssl x509 -req -days "${3:-2}" -in "$work/$2.csr" -CA "$work/ca.crt" -CAkey "$work/ca.key" -CAcreateserial -out "$work/$2.crt" \
    -extfile <(printf 'subjectAltName=DNS:%s\nextendedKeyUsage=serverAuth\n' "$1") 2> /dev/null
}
openssl req -x509 -newkey rsa:2048 -nodes -days 60 -subj "/CN=Invented authority" -addext keyUsage=critical,keyCertSign -keyout "$work/ca.key" -out "$work/ca.crt" 2> /dev/null
certificate mirror.example.com mirror
certificate vardhall.example.com vardhall
certificate other.example.com other
certificate vardhall.example.com expired 0

address=$(ip -4 route get 192.0.2.1 | grep -oP 'src \K\S+')
mkdir "$work/keys" "$work/files" "$work/files/oval" "$work/files/osv" "$work/files/osv/NuGet" "$work/files/dotnet" "$work/files/dotnet/11.0"
chmod 777 "$work/keys"
# On the network of the computer, so the proxy sees its address
docker run --detach --name vh-compose-tools --network host --add-host "vardhall.example.com:$address" --env SSL_CERT_DIR=/etc/ssl/certs:/authority \
  --volume "$work/ca.crt:/authority/ca.crt:ro" --volume "$work/keys:/keys" --volume "$source/compose/examples:/work:ro" --volume "$source/tests/chart/cluster:/test:ro" \
  vardhall-tools:compose-test sleep infinity > /dev/null
chart=tests/chart/cluster/mirror
cp "$chart/products.json" "$chart/versions.yaml" "$work/files"
cp "$chart/releases.json" "$work/files/dotnet/11.0"
docker run --rm --interactive "$nginx" bzip2 -c < "$chart/noble.xml" > "$work/files/oval/com.ubuntu.noble.cve.oval.xml.bz2"
tools pwsh -NoProfile -Command 'Copy-Item /test/mirror/advisory.json /tmp/GHSA-0000-0000-0000.json; Compress-Archive /tmp/GHSA-0000-0000-0000.json /tmp/all.zip; [Convert]::ToBase64String([IO.File]::ReadAllBytes("/tmp/all.zip"))' \
  | base64 -d > "$work/files/osv/NuGet/all.zip"
sed 's/8443/18443/; s/tls\.crt/mirror.crt/; s/tls\.key/mirror.key/' "$chart/nginx.conf" > "$work/nginx.conf"
mkdir "$work/tls"
cp "$work/mirror.crt" "$work/mirror.key" "$work/tls"
chmod -R a+rX "$work"
docker run --detach --name vh-compose-mirror --network host --volume "$work/nginx.conf:/etc/nginx/nginx.conf:ro" --volume "$work/tls:/tls:ro" --volume "$work/files:/files:ro" \
  "$nginx" > /dev/null

# The files of the release, as somebody gets them
bash scripts/package-compose.sh "$version" "$work"
place() {
  mkdir "$work/$1"
  tar -xzf "$work/vardhall-compose-$version.tar.gz" -C "$work/$1"
  cd "$work/$1/vardhall-compose"
}
set_to() {
  sed -i "/^#\?$1=/d" .env
  echo "$1=$2" >> .env
}
# The commands of the wiki themselves, so it cannot differ: the block with this text
commands() {
  awk -v text="$1" '/^ *```/ { if (inside && found) { printf "%s", block; exit } inside = !inside; found = 0; block = ""; next } inside { block = block $0 "\n"; if (index($0, text)) found = 1 }' "$source/$wiki" > "$work/commands"
  test -s "$work/commands" || fail "The wiki has no block with $1"
  cat "$work/commands"
}
# It has to fail with this text
refused() {
  local text=$1
  shift
  if "$@" > "$work/said" 2>&1; then
    cat "$work/said"
    fail "It was not refused: $text"
  fi
  grep -m 1 -F -- "$text" "$work/said" || {
    cat "$work/said"
    fail "It did not say: $text"
  }
}
sql() { docker compose exec -T database psql --no-psqlrc --no-align --tuples-only --set ON_ERROR_STOP=1 --dbname "$1" --command "$2"; }
# What runs, except what ends by itself
running() { docker compose ps --format '{{.Service}} {{.ID}}' | sort; }
same() { diff "$1" "$2" || fail "$3"; }
# Since the last "from_now", because the containers that end by themselves are used again
logs() { docker compose logs --no-log-prefix --since "$since" "$1"; }
# What a part said, without the noise of a pipe that ends early
says() {
  logs "$1" > "$work/said" 2>&1
  grep -m 1 -F -- "$2" "$work/said" || fail "$1 never said: $2"
}
from_now() { since=$(date -u +%FT%TZ); }
from_now

step "What is missing or wrong is refused, and nothing is changed"
place one
grep -qx /secrets/ .gitignore
if grep version .gitignore; then fail "Git would ignore the version"; fi
refused 'The file .env is missing' ./start.sh
cp .env.example .env
{
  echo "COMPOSE_PROJECT_NAME=$one"
  echo "COMPOSE_FILE=compose.yaml:$source/tests/compose/offline.yaml"
  echo "TEST_NETWORK=10.213.42"
  # Not all addresses, because some runners of GitHub have a program of their own on 127.0.0.2:443
  # https://github.com/actions/runner-images/issues/15496
  echo "VARDHALL_LISTEN=$address"
} >> .env
# One at a time, because Compose names any of those that are missing
set_to VARDHALL_CERTIFICATE own
refused 'Write the name of the host' ./start.sh
set_to VARDHALL_HOST vardhall.example.com
set_to VARDHALL_CERTIFICATE ''
refused 'Write own or automatic' ./start.sh
set_to VARDHALL_CERTIFICATE own
set_to VARDHALL_VERSION ''
refused 'Write the version of the release' ./start.sh
set_to VARDHALL_VERSION 98.7.6
refused "The files here are of version $version" ./start.sh
set_to VARDHALL_VERSION "$version"
refused 'own/https/certificate.pem is missing' ./start.sh
give() {
  cp "$work/$1.crt" own/https/certificate.pem
  cp "$work/${2:-$1}.key" own/https/key.pem
}
give other
refused 'is not for vardhall.example.com' ./start.sh
give expired
refused 'has expired' ./start.sh
give vardhall other
refused 'does not belong to the certificate' ./start.sh
give vardhall
for wrong in '*' 'https://vardhall.example.com' 'vardhall.example.com;*'; do
  set_to VARDHALL_HOST "'$wrong'"
  refused 'VARDHALL_HOST in the file .env has to be one name' ./start.sh
done
set_to VARDHALL_HOST vardhall.example.com
set_to VARDHALL_CERTIFICATE none
refused 'has to be own or automatic' ./start.sh
set_to VARDHALL_CERTIFICATE own
for file in vardhall-database-password dependency-track-database-password secret-store-key administrator.env plugin.env; do
  cp "secrets/$file" "$work/secret"
  echo WRONG=short > "secrets/$file"
  refused "The file secrets/$file has to have one line" ./start.sh
  cp "$work/secret" "secrets/$file"
done
for file in support-dates.json dependency-track.json rules/invented.json; do
  for content in '{"a": 1,}' ''; do
    echo "$content" > "own/$file"
    refused "The file own/$file is not valid JSON" ./start.sh
  done
  rm "own/$file"
done
{
  cat "$work/ca.crt"
  sed 's/^M/!/' "$work/mirror.crt"
} > own/certificates/invented.pem
refused 'The file own/certificates/invented.pem is not a certificate' ./start.sh
echo text > own/certificates/invented.pem
refused 'The file own/certificates/invented.pem is not a certificate' ./start.sh
rm own/certificates/invented.pem
ln -s "$work/ca.crt" own/certificates/invented.crt
refused 'The file own/certificates/invented.crt is a link' ./start.sh
rm own/certificates/invented.crt
for command in ./start.sh ./backup.sh; do
  refused 'Another ./start.sh or ./backup.sh runs here' flock compose.yaml "$command"
done
refused "didn't complete successfully" docker compose up --detach
says files 'Use ./start.sh'
docker compose down --volumes 2> /dev/null
test -z "$(docker volume ls --quiet --filter "label=com.docker.compose.project=$one")"

step "A new installation"
# A secret of its own is used, and the others are made
rm -r secrets
mkdir secrets
echo VARDHALL_DEPENDENCY_TRACK_PASSWORD=invented-password_of-its-own > secrets/administrator.env
chmod 644 secrets/administrator.env
cp "$work/ca.crt" own/certificates
cp "$source/tests/chart/cluster/support-dates.json" own
cp "$source/tests/chart/cluster/rules.json" own/rules
jq '.extensions["vuln-data-source/nvd"].enabled = false | .extensions["vuln-data-source/osv"] += {dataUrl: "https://mirror.example.com:18443/osv", ecosystems: ["NuGet"]}' files/dependency-track.json > own/dependency-track.json
cat > own/plugins.env <<'ENV'
endoflife-date=https://mirror.example.com:18443/products.json
ubuntu-releases=noble
dotnet-releases=11.0
ubuntu-security=https://mirror.example.com:18443/oval/
dotnet-metadata=https://mirror.example.com:18443/dotnet/
list=https://mirror.example.com:18443/versions.yaml
ENV
set_to VARDHALL_KUBERNETES_VERSION 1.33
set_to VARDHALL_DEPENDENCY_TRACK_DESTINATIONS external,mirror.example.com
time ./start.sh
docker compose ps --all --format 'table {{.Service}}\t{{.Status}}\t{{.Ports}}'
grep -qx VARDHALL_DEPENDENCY_TRACK_PASSWORD=invented-password_of-its-own secrets/administrator.env
if find secrets own .env -perm /077 | grep .; then fail "Others can read these files"; fi
says registries NUGET/nuget-gallery
says registries 'Only the registries of the settings can be on'
says trust '1 certificates added'
says prepare 'its own password now'
test "$(sql dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
# The values of the secrets are in no log, and in no container except where the wiki says it
for file in secrets/*; do
  value=$(sed 's/^[A-Z_]*=//' "$file")
  if docker compose logs 2>&1 | grep -F -- "$value" > /dev/null; then fail "$file is in a log"; fi
  holders=$(docker compose ps --all --format '{{.Service}} {{.ID}}' | while read -r service id; do
    if docker inspect "$id" | grep -F -- "$value" > /dev/null; then echo "$service"; fi
  done | sort | xargs)
  case $file in
    */plugin.env) expected='dependency-track-plugin end-of-life-plugin fixed-versions-plugin hub kubernetes-plugin' ;;
    */administrator.env) expected=prepare ;;
    *) expected= ;;
  esac
  test "$holders" = "$expected" || fail "$file is a variable of: $holders"
done

step "The first visit"
visit=$(commands 'recover --account admin' | bash | grep '^link#\|/link#' | tail -1)
tools pwsh -NoProfile /test/visit.ps1 -Hub https://vardhall.example.com -Link "$visit" -Address "$address"
ask() { curl --silent --show-error --cacert "$work/ca.crt" --resolve "vardhall.example.com:443:$address" --resolve "vardhall.example.com:80:$address" "$@"; }
ask --head http://vardhall.example.com/ | tr -d '\r' | grep -i '^location: https://vardhall.example.com/$'
ask --head https://vardhall.example.com/ | tr -d '\r' | grep -i '^strict-transport-security: max-age=31536000$'
# The proxy has no page for another name
size=$(ask --output /dev/null --write-out '%{size_download}' --header 'Host: other.example.com' https://vardhall.example.com/)
test "$size" = 0
says dependency-track 'Finished ecosystem NuGet: processed 1 '

upload() { tools sh -c "VARDHALL_HUB_KEY=\$(cat /keys/Upload) vardhall upload --sbom $1 --name $2 --version $3 --latest --hub https://vardhall.example.com"; }
answer() { ask --fail --header "Authorization: Bearer $(cat "$work/keys/Read")" "https://vardhall.example.com/$1"; }
# Asks the plugins again. By itself, the hub does it every five minutes
again() {
  local hub
  hub=$(docker compose ps --quiet hub)
  docker stop "$hub" > /dev/null
  sql vardhall 'DELETE FROM plugin_answers' > /dev/null
  docker start "$hub" > /dev/null
}
shows() {
  for _ in $(seq 300); do
    if answer "$1" 2> /dev/null | grep -o "$2"; then
      return
    fi
    sleep 2
  done
  fail "$1 never had $2"
}
finding='"vulnerability":"CVE-2026-0000","component":"pkg:nuget/Newtonsoft.Json@12.0.1"'

step "An upload with a finding, and own support dates"
upload shop-cart-3.1.0.cdx.json registry.example.com/web/shop-cart 3.1.0
upload shop-1.5.0.cdx.json registry.example.com/web/shop 1.5.0
imported() {
  for _ in $(seq 60); do
    if [ "$(sql dtrack 'SELECT count(*) FROM "FINDINGATTRIBUTION"')" = 1 ]; then return; fi
    sleep 1
  done
  fail "Dependency-Track found nothing"
}
imported
again
shows 'api/vulnerabilities?use=Newest' "$finding"
shows 'api/support?use=Newest' '"lastDay":"2032-04-30"'

step "Two uploads of 100 MB at the same time"
# Different texts, but not random ones, as in a real SBOM
awk 'BEGIN {
  printf "{\"bomFormat\":\"CycloneDX\",\"specVersion\":\"1.6\",\"version\":1,\"metadata\":{\"component\":{\"type\":\"container\",\"bom-ref\":\"root\",\"name\":\"large\",\"version\":\"1\"}},\"components\":["
  srand(1)
  for (i = 0; i < 1120; i++) {
    printf "%s{\"type\":\"library\",\"bom-ref\":\"c%d\",\"name\":\"Invented.Large%d\",\"version\":\"1.0.0\",\"purl\":\"pkg:nuget/Invented.Large%d@1.0.0\",\"pedigree\":{\"notes\":\"", (i ? "," : ""), i, i, i
    for (j = 0; j < 1200; j++) printf "/usr/share/invented/%08x/library-of-the-application-with-a-long-name.dll ", rand() * 2147483647
    printf "\"}}"
  }
  printf "]}"
}' > "$work/keys/large.cdx.json"
ls -l "$work/keys/large.cdx.json"
test "$(stat -c %s "$work/keys/large.cdx.json")" -gt 100000000
running > "$work/before"
uploads=()
for name in first second; do
  upload /keys/large.cdx.json "registry.example.com/large/$name" 1 &
  uploads+=($!)
done
for one_upload in "${uploads[@]}"; do
  wait "$one_upload"
done
rm "$work/keys/large.cdx.json"
# The hub refuses the first one because it is no SBOM, and the proxy the second one because it is too large
send() { head -c "$1" /dev/zero | ask --output /dev/null --write-out '%{http_code}' --header "Authorization: Bearer $(cat "$work/keys/Upload")" --header 'Expect:' --data-binary @- 'https://vardhall.example.com/api/v1/uploads?name=invented&version=1' || true; }
test "$(send 28M)" = 400
large=$(send 101M)
test "$large" = 413 || fail "The answer to 101 MB is $large"
running | same "$work/before" - "Something started again"
restarts=$(docker compose ps --quiet | xargs docker inspect --format '{{.RestartCount}}' | sort -u)
test "$restarts" = 0 || fail "Restarts: $restarts"

step "Who can connect to whom"
id() { docker compose ps --quiet "$1"; }
# The address of a part, in the network of the third argument
address_in() {
  local found
  found=$(docker inspect "$1" | jq -r --arg network "$2" '.[0].NetworkSettings.Networks[$network].IPAddress')
  [[ $found =~ ^[0-9.]+$ ]] || fail "$1 has no address in $2: $found" >&2
  echo "$found"
}
# From inside a network. "open" when somebody answers, and nothing when the container did not run
connect() {
  docker run --rm --network "$1" vardhall-tools:compose-test bash -c "if timeout 4 bash -c ': < /dev/tcp/$2/$3' 2> /dev/null; then echo open; else echo closed; fi"
}
# From, the container that listens, its network and port, and what has to come out. The container itself has to reach its address in any case,
# so "closed" is not only a wrong address
expect() {
  local target result
  target=$(address_in "$2" "$3")
  result=$(connect "container:$2" "$target" "$4")
  test "$result" = open || fail "Nothing listens on $target:$4 in $3"
  result=$(connect "$1" "$target" "$4")
  test "$result" = "$5" || fail "$target:$4 in $3 is $result from $1, and has to be $5"
}
while read -r from to network port expected; do
  expect "container:$(id "$from")" "$(id "$to")" "${one}_$network" "$port" "$expected" < /dev/null
  echo "$from -> $to:$port in $network $expected"
done <<'LINES'
proxy hub front 8080 open
hub database hub-database 5432 open
hub dependency-track-plugin dependency-track-plugin 8080 open
hub end-of-life-plugin end-of-life-plugin 8080 open
hub fixed-versions-plugin fixed-versions-plugin 8080 open
hub kubernetes-plugin kubernetes-plugin 8080 open
dependency-track-plugin dependency-track sources 8080 open
dependency-track database dependency-track-database 5432 open
proxy database hub-database 5432 closed
proxy dependency-track sources 8080 closed
proxy end-of-life-plugin end-of-life-plugin 8080 closed
hub dependency-track sources 8080 closed
hub dependency-track internet 8080 closed
end-of-life-plugin kubernetes-plugin internet 8080 closed
end-of-life-plugin kubernetes-plugin kubernetes-plugin 8080 closed
end-of-life-plugin dependency-track internet 8080 closed
end-of-life-plugin dependency-track internet 9000 closed
end-of-life-plugin dependency-track sources 8080 closed
end-of-life-plugin database hub-database 5432 closed
kubernetes-plugin fixed-versions-plugin internet 8080 closed
dependency-track kubernetes-plugin internet 8080 closed
dependency-track-plugin database dependency-track-database 5432 closed
LINES
# From another network of the computer, as from another computer, only the proxy
test "$(connect bridge "$address" 443)" = open
# The hub and the plugin for Dependency-Track have no way out, not even to this computer
for part in hub dependency-track-plugin; do
  test "$(connect "container:$(id "$part")" "$address" 443)" = closed || fail "$part has a way out"
done
expect bridge "$(id hub)" "${one}_front" 8080 closed
expect bridge "$(id dependency-track)" "${one}_internet" 8080 closed
expect bridge "$(id database)" "${one}_hub-database" 5432 closed
# The network with the way out as it is delivered, because offline.yaml changes it. In a network without its options, the same is open
COMPOSE_FILE=compose.yaml docker compose config --format json | jq '.networks.internet' > "$work/internet.json"
jq -e '.internal != true' "$work/internet.json" > /dev/null
mapfile -t options < <(jq -r '.driver_opts | to_entries[] | "--opt=\(.key)=\(.value)"' "$work/internet.json")
echo "The network internet has ${options[*]}"
docker network create "${options[@]}" vh-compose-delivered > /dev/null
docker network create vh-compose-plain > /dev/null
docker run --detach --name vh-compose-listener --network vh-compose-delivered "$nginx" > /dev/null
docker network connect vh-compose-plain vh-compose-listener
sleep 2
expect vh-compose-plain vh-compose-listener vh-compose-plain 80 open
expect vh-compose-delivered vh-compose-listener vh-compose-delivered 80 closed
published=$(docker ps --filter "label=com.docker.compose.project=$one" --format '{{.Label "com.docker.compose.service"}} {{.Ports}}' | grep -e '->')
echo "$published"
test "$(cut -d ' ' -f 1 <<< "$published")" = proxy

step "A second run changes nothing"
state() {
  running | grep -v '^dependency-track-plugin '
  sha256sum secrets/*
  docker volume ls --quiet | wc -l
}
state > "$work/before"
from_now
# An installation of a version without this file always included both
mv last-start "$work/last-start"
set_to VARDHALL_POSTGRESQL_INSTALL false
refused "The data until now stay in the volume ${one}_database" ./start.sh
set_to VARDHALL_POSTGRESQL_INSTALL true
time ./start.sh
same "$work/last-start" last-start "It notes something else"
state | same "$work/before" - "Something changed"
again
shows 'api/vulnerabilities?use=Newest' "$finding"
if logs prepare | grep 'its own password now'; then fail "The password was changed again"; fi
sql dtrack 'SELECT count(*) FROM "APIKEY"' > "$work/keys-left"
test "$(cat "$work/keys-left")" = 1 || fail "There are $(cat "$work/keys-left") keys"

step "Without ./start.sh, nothing is changed"
running > "$work/before"
from_now
refused "didn't complete successfully" docker compose up --detach
says files 'Use ./start.sh'
running | same "$work/before" - "Something changed"

step "A wrong file or a missing secret stops it"
cp own/support-dates.json "$work/support-dates.json"
echo '[' > own/support-dates.json
refused 'The file own/support-dates.json is not valid JSON' ./start.sh
cp "$work/support-dates.json" own/support-dates.json
for file in secrets/*; do
  mv "$file" "$work/secret"
  refused "The file $file is missing, but it belongs to the data" ./start.sh
  test ! -e "$file"
  mv "$work/secret" "$file"
done
running | same "$work/before" - "Something changed"

step "A hub that ends right after its start"
# Valid JSON, but no support dates
echo '{"invented": 1}' > own/support-dates.json
refused 'support-dates.json' ./start.sh
if grep 'Vardhall runs' "$work/said"; then fail "It does not run"; fi
grep 'The hub does not answer\|Not everything started' "$work/said"
cp "$work/support-dates.json" own/support-dates.json
# At once, while Docker still knows how it was
./start.sh > "$work/said" 2>&1 || {
  cat "$work/said"
  fail "It does not start with the corrected file"
}
docker compose stop database > /dev/null 2>&1
sleep 45
./start.sh > "$work/said" 2>&1 || {
  cat "$work/said"
  fail "It does not start after the database was away"
}

step "A new certificate"
seen() { openssl s_client -connect "$address:443" -servername vardhall.example.com < /dev/null 2> /dev/null | openssl x509 -noout -fingerprint; }
seen > "$work/first"
certificate vardhall.example.com vardhall
give vardhall
./start.sh > /dev/null 2>&1
seen > "$work/second"
if cmp "$work/first" "$work/second"; then fail "The proxy still has the old certificate"; fi

step "Another version, with registries that are on"
docker tag "yextly/vardhall-hub:$version" yextly/vardhall-hub:0.0.0-compose-next
for part in dependency-track end-of-life fixed-versions kubernetes; do
  docker tag "yextly/vardhall-$part-plugin:$version" "yextly/vardhall-$part-plugin:0.0.0-compose-next"
done
set_to VARDHALL_VERSION 0.0.0-compose-next
echo 0.0.0-compose-next > version
sql dtrack "UPDATE \"REPOSITORY\" SET \"ENABLED\" = true WHERE \"IDENTIFIER\" = 'nuget-gallery'" > /dev/null
sql dtrack 'ALTER TABLE "REPOSITORY" RENAME COLUMN "ENABLED" TO "ACTIVE"' > /dev/null
from_now
refused 'Not everything started' ./start.sh
grep 'Everything stops first' "$work/said"
says registries 'could not be switched off. The table REPOSITORY could not be changed'
test -z "$(docker compose ps --quiet dependency-track)" || fail "Dependency-Track runs"
# This starts everything, whatever happened before
from_now
docker compose restart > /dev/null 2>&1
sleep 20
says dependency-track 'does not start, because it is not sure that its public package registries are off. Run ./start.sh'
if logs dependency-track | grep -v 'does not start, because\|/closed/registries'; then fail "Dependency-Track started"; fi
sql dtrack 'ALTER TABLE "REPOSITORY" RENAME COLUMN "ACTIVE" TO "ENABLED"' > /dev/null
from_now
./start.sh > /dev/null 2>&1
says registries NUGET/nuget-gallery
test "$(sql dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
docker compose ps --format '{{.Image}}' | grep vardhall- > "$work/images"
if grep -v 0.0.0-compose-next "$work/images"; then fail "The version before runs"; fi
again
shows 'api/vulnerabilities?use=Newest' "$finding"

step "A restart of the containers, as with the server, and one by Compose"
restarted() {
  for _ in $(seq 60); do
    if [ "$(ask --output /dev/null --write-out '%{http_code}' https://vardhall.example.com/ || true)" = 200 ]; then break; fi
    sleep 2
  done
  again
  shows 'api/vulnerabilities?use=Newest' "$finding"
  test "$(sql dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
}
docker compose ps --quiet | xargs docker restart > /dev/null
restarted
docker compose restart > /dev/null 2>&1
restarted

step "A backup"
sql vardhall "INSERT INTO decisions (\"Id\", \"Vulnerability\", \"Component\", \"Kind\", \"Scope\", \"IsContainer\", \"Reason\", \"MadeBy\", \"MadeAt\")
  VALUES (gen_random_uuid(), 'CVE-2026-0000', 'pkg:nuget/Newtonsoft.Json', 'NotAffected', 'Everywhere', false, 'Invented', 'admin', now())" > /dev/null
data() {
  local table
  for table in accounts builds decisions keys own_rules expiry; do
    sql vardhall "SELECT query_to_xml('SELECT * FROM $table ORDER BY 1', true, false, '')"
  done
  sql dtrack 'SELECT "NAME", "VERSION" FROM "PROJECT" ORDER BY 1, 2'
  sql dtrack 'SELECT count(*) FROM "COMPONENT"'
  sql dtrack 'SELECT count(*) FROM "FINDINGATTRIBUTION"'
}
# Vardhall works meanwhile, so only a backup without a change around it can be compared
for _ in $(seq 5); do
  sleep 2
  data > "$work/data"
  commands './backup.sh' | bash
  data > "$work/after"
  if cmp "$work/data" "$work/after"; then break; fi
done
cmp "$work/data" "$work/after" || fail "The data change all the time"
wc -l "$work/data"
for backup in "$PWD"/backups/20*; do :; done
ls -la "$backup"
sha256sum "$backup"/*.dump > "$work/dumps"
docker compose stop hub dependency-track > /dev/null 2>&1
# One that fails, in a folder that is named from another one
sql vardhall 'ALTER DATABASE dtrack RENAME TO other' > /dev/null
if (cd "$work" && one/vardhall-compose/backup.sh failing) > "$work/said" 2>&1; then fail "A failed backup is no error"; fi
grep 'This backup failed' "$work/said"
compgen -G "$work/failing/*.partial"
sql vardhall 'ALTER DATABASE other RENAME TO dtrack' > /dev/null
sha256sum --check --quiet "$work/dumps"
docker compose stop > /dev/null 2>&1

step "The restore in an empty place, with the commands of the wiki"
place two
commands 'cp -r "$folder/.env"' | sed "s#^folder=.*#folder=$backup#" > "$work/bring-back.sh"
bash "$work/bring-back.sh"
echo 0.0.0-compose-next > version
set_to COMPOSE_PROJECT_NAME "$two"
set_to TEST_NETWORK 10.213.44
set_to VARDHALL_PROXY_NETWORK 10.213.43.0/28
commands 'dropdb --force' | sed "s#^folder=.*#folder=$backup#" > "$work/restore.sh"
same "$backup/last-start" last-start "It did not come back"
mv secrets "$work/secrets"
refused 'is missing, but it belongs to the data' ./start.sh database
# Somebody who starts it before the files are back gets other secrets, and has to begin again
mv last-start "$work/last-start"
./start.sh database > /dev/null 2>&1
rm -r secrets
mv "$work/secrets" secrets
mv "$work/last-start" last-start
refused 'Not everything started' bash "$work/restore.sh"
commands 'docker compose down --volumes' | bash 2> /dev/null
# Only a newer backup is refused. The others get as far as start.sh, which compares the files with .env
for older in 0.0.0-compose-a 0.0.0-compose 0.0.0-1; do
  echo "$older" > version
  refused "The backup is of version 0.0.0-compose-next, which is newer than the files here, $older" bash "$work/restore.sh"
done
for newer in 0.0.0 0.0.1-rc.1 0.10.0; do
  echo "$newer" > version
  refused "The files here are of version $newer" bash "$work/restore.sh"
done
echo 0.0.0-compose-next > version
for wrong in empty cut; do
  for database in vardhall dtrack; do
    cp -r "$backup" "$work/$wrong-$database"
    if [ "$wrong" = empty ]; then : > "$work/$wrong-$database/$database.dump"; else head -c -1 "$backup/$database.dump" > "$work/$wrong-$database/$database.dump"; fi
  done
done
for folder in nowhere "$work/empty-vardhall" "$work/empty-dtrack" "$work/cut-vardhall" "$work/cut-dtrack"; do
  sed "s#^folder=.*#folder=$folder#" "$work/restore.sh" > "$work/refused.sh"
  if bash "$work/refused.sh" > "$work/said" 2>&1; then fail "$folder was restored"; fi
  if grep 'are back' "$work/said"; then exit 1; fi
  cat "$work/said" >> "$work/all-said"
done
grep 'There are secrets but no data' "$work/all-said"
test "$(sql dtrack 'SELECT count(*) FROM information_schema.tables WHERE table_schema = $$public$$')" = 0
time bash "$work/restore.sh"
data | same "$work/data" - "The data are different"
again
shows 'api/vulnerabilities?use=Newest' "$finding"

step "The restore over data"
upload shop-cart-3.2.0.cdx.json registry.example.com/web/shop-cart 3.2.0
bash "$work/restore.sh" > "$work/said" 2>&1 || {
  cat "$work/said"
  fail "The restore over data"
}
data | same "$work/data" - "The data are different"

step "Only the volume of the database is deleted, as for a new major version of PostgreSQL"
notes() { docker run --rm --volume "${two}_closed:/closed:ro" vardhall-tools:compose-test ls /closed | xargs; }
test "$(notes)" = 'registries tables'
names() { docker volume ls --quiet | sort; }
names > "$work/volumes"
docker compose down 2> /dev/null
names | same "$work/volumes" - "\"down\" leaves or deletes a volume"
docker volume rm "${two}_database" > /dev/null
# The next database can only come from start.sh, which first deletes the notes about the one before
./start.sh database > /dev/null 2>&1
test -z "$(notes)" || fail "There are notes about a database that is gone: $(notes)"
from_now
docker compose up --no-deps --detach dependency-track 2> /dev/null
sleep 5
says dependency-track 'does not start, because it is not sure that its public package registries are off'
bash "$work/restore.sh" > "$work/said" 2>&1 || {
  cat "$work/said"
  fail "The restore in a new volume"
}
data | same "$work/data" - "The data are different"
test "$(notes)" = 'registries tables'

step "An automatic certificate, other ports on all addresses, and no files of its own"
cat > "$work/acme" <<'CADDY'
{
	admin off
	http_port 18445
	https_port 18444
	pki {
		ca local {
			root {
				cert /authority/ca.crt
				key /authority/ca.key
			}
		}
	}
}
acme.example.com {
	tls internal
	acme_server
}
CADDY
docker run --detach --name vh-compose-acme --network host --add-host "vardhall.example.com:$address" --volume "$work/acme:/etc/caddy/Caddyfile:ro" \
  --volume "$work/ca.crt:/authority/ca.crt:ro" --volume "$work/ca.key:/authority/ca.key:ro" "$(sed -n 's/^ *image: \(.*caddy:.*\)/\1/p' compose.yaml)" > /dev/null
set_to VARDHALL_CERTIFICATE automatic
set_to VARDHALL_ACME_DIRECTORY https://acme.example.com:18444/acme/local/directory
./start.sh 2> /dev/null | grep 'A new certificate needs about a minute'
for _ in $(seq 60); do
  if ask --output /dev/null https://vardhall.example.com/ 2> /dev/null; then break; fi
  sleep 2
done
openssl s_client -connect "$address:443" -servername vardhall.example.com < /dev/null 2> /dev/null | openssl x509 -noout -issuer | tee "$work/issuer"
grep -q 'Caddy Local Authority' "$work/issuer"
answer 'api/vulnerabilities?use=Newest' > /dev/null
set_to VARDHALL_CERTIFICATE own
set_to VARDHALL_HTTP_PORT 18080
set_to VARDHALL_HTTPS_PORT 18446
sed -i '/^VARDHALL_LISTEN=/d' .env
rm -r own/support-dates.json own/rules own/plugins.env own/dependency-track.json own/certificates
./start.sh > /dev/null 2>&1
curl --silent --head --resolve "vardhall.example.com:18080:$address" http://vardhall.example.com:18080/ | tr -d '\r' | grep -i '^location: https://vardhall.example.com/$'
curl --silent --fail --output /dev/null --cacert "$work/ca.crt" --resolve "vardhall.example.com:18446:$address" https://vardhall.example.com:18446/
curl --silent --fail --output /dev/null --cacert "$work/ca.crt" --resolve "vardhall.example.com:18446:127.0.0.1" https://vardhall.example.com:18446/

step "Your own PostgreSQL and Dependency-Track"
docker compose stop > /dev/null 2>&1
sql_there() { docker exec vh-compose-postgresql psql --port 18447 --username postgres --no-psqlrc --no-align --tuples-only --set ON_ERROR_STOP=1 --dbname "$1" --command "$2"; }
certificate postgresql.example.com postgresql
certificate dependency-track.example.com dependency-track
mkdir "$work/postgresql"
cp "$work/postgresql.crt" "$work/postgresql.key" "$work/postgresql"
chmod -R a+rX "$work/postgresql"
# PostgreSQL wants to own its key
docker run --detach --name vh-compose-postgresql --network host --volume "$work/postgresql:/tls:ro" --env POSTGRES_PASSWORD=invented --entrypoint bash \
  "$(sed -n 's/^ *image: \(.*postgres:.*\)/\1/p' compose.yaml)" \
  -c 'mkdir /keys && install -o postgres -m 600 /tls/* /keys && exec docker-entrypoint.sh postgres -c port=18447 -c ssl=on -c ssl_cert_file=/keys/postgresql.crt -c ssl_key_file=/keys/postgresql.key' > /dev/null
for _ in $(seq 60); do
  # The first server, which makes the data, does not listen for others
  if docker exec vh-compose-postgresql pg_isready --quiet --host 127.0.0.1 --port 18447; then break; fi
  sleep 1
done
# The third one is for the other Dependency-Track. The characters are those that Compose or Java could change
password='Inv$ented "1'"'"'#%{x}'
doubled=$(sed "s/'/''/g" <<< "$password")
for name in vardhall:vh_account dtrack:dt_account other:other; do
  sql_there postgres "CREATE ROLE ${name#*:} LOGIN PASSWORD '$doubled'" > /dev/null
  sql_there postgres "CREATE DATABASE ${name%:*} OWNER ${name#*:}" > /dev/null
done
accounts() { sql_there postgres "SELECT rolname, rolpassword FROM pg_authid ORDER BY 1; SELECT datname FROM pg_database ORDER BY 1"; }
accounts > "$work/accounts"

docker network create --internal --subnet 10.213.47.0/28 --gateway 10.213.47.1 vh-compose-other > /dev/null
docker run --detach --name vh-compose-dependency-track --network vh-compose-other --env DT_DATASOURCE_URL="jdbc:postgresql://10.213.47.1:18447/other?sslmode=require" \
  --env DT_DATASOURCE_USERNAME=other --env DT_DATASOURCE_PASSWORD="$password" --env DT_SECRET_MANAGEMENT_DATABASE_KEK="$(openssl rand -base64 32)" \
  "$(sed -n 's/^ *image: .*\(docker.io\/dependencytrack.*\)/\1/p' compose.yaml)" > /dev/null
other=$(address_in vh-compose-dependency-track vh-compose-other)
docker run --rm --network vh-compose-other --user "$(command id -u)" --volume "$PWD/files:/files:ro" --volume "$work/keys:/keys" --env VARDHALL_DEPENDENCY_TRACK_PASSWORD=invented-password_of-the-other \
  "yextly/vardhall-dependency-track-plugin:$version" prepare "--dependency-track=http://$other:8080" --settings=/files/dependency-track.json --key-file=/keys/reading-key
cat > "$work/other.conf" <<NGINX
events {}
http {
  client_max_body_size 200m;
  server {
    listen 18448 ssl;
    ssl_certificate /tls/dependency-track.crt;
    ssl_certificate_key /tls/dependency-track.key;
    location / { proxy_pass http://$other:8080; }
  }
}
NGINX
cp "$work/dependency-track.crt" "$work/dependency-track.key" "$work/tls"
chmod -R a+rX "$work/tls" "$work/other.conf"
docker run --detach --name vh-compose-other-proxy --network host --volume "$work/other.conf:/etc/nginx/nginx.conf:ro" --volume "$work/tls:/tls:ro" "$nginx" > /dev/null

place three
cp .env.example .env
set_to COMPOSE_PROJECT_NAME "$three"
set_to COMPOSE_FILE "compose.yaml:$source/tests/compose/offline.yaml:$source/tests/compose/own-parts.yaml"
set_to TEST_NETWORK 10.213.46
set_to TEST_DATABASE_NETWORK 10.213.48
set_to TEST_ADDRESS "$address"
set_to VARDHALL_LISTEN "$address"
set_to VARDHALL_PROXY_NETWORK 10.213.45.0/28
set_to VARDHALL_HOST vardhall.example.com
set_to VARDHALL_CERTIFICATE own
set_to VARDHALL_KUBERNETES_VERSION 1.33
cp -r "$work/one/vardhall-compose/own" .
mv own/dependency-track.json "$work/settings.json"
set_to VARDHALL_POSTGRESQL_INSTALL no
refused 'service "no" not found in files/true-or-false.yaml' ./start.sh
set_to VARDHALL_POSTGRESQL_INSTALL true
mkdir own/postgresql own/dependency-track
refused 'own/postgresql has no effect' ./start.sh
set_to VARDHALL_POSTGRESQL_INSTALL false
refused 'own/postgresql/connection is missing' ./start.sh
connection="Host=postgresql.example.com;Port=18447;Database=vardhall;Username=vh_account;Password='$doubled';SSL Mode=VerifyFull;Maximum Pool Size=50"
echo "${connection/postgresql.example.com/localhost}" > own/postgresql/connection
refused 'leads to the container itself' ./start.sh
echo "${connection/Password/Other}" > own/postgresql/connection
refused 'own/postgresql/connection has no password' ./start.sh
echo "$connection" > own/postgresql/connection
refused 'own/postgresql/dependency-track-username is missing' ./start.sh
set_to VARDHALL_DEPENDENCY_TRACK_ADDRESS https://dependency-track.example.com:18448
echo dt_account > own/postgresql/dependency-track-username
echo "$password" > own/postgresql/dependency-track-password
echo 'jdbc:postgresql://postgresql.example.com:18447/dtrack?sslmode=verify-full&sslrootcert=/certificates/none.crt' > own/postgresql/dependency-track-url
refused 'sslrootcert in own/postgresql/dependency-track-url' ./start.sh
sed -i 's/none/ca/' own/postgresql/dependency-track-url
refused 'VARDHALL_DEPENDENCY_TRACK_ADDRESS in the file .env has no effect' ./start.sh
set_to VARDHALL_DEPENDENCY_TRACK_INSTALL false
refused 'own/postgresql/dependency-track-url has no effect' ./start.sh
mkdir "$work/kept"
mv own/postgresql/dependency-track-* "$work/kept"
refused 'own/dependency-track/reading-key is missing' ./start.sh
cp "$work/keys/reading-key" own/dependency-track/reading-key
set_to VARDHALL_DEPENDENCY_TRACK_DESTINATIONS external
refused 'VARDHALL_DEPENDENCY_TRACK_DESTINATIONS in the file .env has no effect' ./start.sh
set_to VARDHALL_DEPENDENCY_TRACK_DESTINATIONS ''
refused 'only everything can be started' ./start.sh database
test -z "$(docker compose ps --all --quiet)"

parts() { docker compose ps --all --format '{{.Service}}' | sort | xargs; }
first_visit() {
  visit=$(commands 'recover --account admin' | bash | grep '^link#\|/link#' | tail -1)
  tools pwsh -NoProfile /test/visit.ps1 -Hub https://vardhall.example.com -Link "$visit" -Address "$address"
}
other_state() { sql_there other 'SELECT count(*) FROM "APIKEY"; SELECT "TYPE", "IDENTIFIER", "ENABLED" FROM "REPOSITORY" ORDER BY 1, 2'; }
project_there() { test "$(sql_there "$1" "SELECT count(*) FROM \"PROJECT\" WHERE \"NAME\" LIKE '%shop-cart' AND \"VERSION\" = '$2'")" = 1 || fail "$1 has no shop-cart $2"; }
encrypted() { test "$(sql_there postgres "SELECT bool_and(ssl) FROM pg_stat_ssl JOIN pg_stat_activity USING (pid) WHERE usename = '$1'")" = t || fail "$1 is not encrypted"; }
other_state > "$work/other-state"
# The attempts with the included parts made theirs
rm -r secrets
time ./start.sh 2> /dev/null
test "$(parts)" = 'dependency-track-plugin end-of-life-plugin files fixed-versions-plugin hub kubernetes-plugin proxy setup' || fail "The parts are: $(parts)"
test "$(ls secrets)" = plugin.env
first_visit
upload shop-cart-3.1.0.cdx.json registry.example.com/web/shop-cart 3.1.0
project_there other 3.1.0
encrypted vh_account
running | grep -v '^dependency-track-plugin ' > "$work/before"
./start.sh > /dev/null 2>&1
running | grep -v '^dependency-track-plugin ' | same "$work/before" - "Something changed"
other_state | same "$work/other-state" - "The other Dependency-Track was changed"
# The last backup, and what it says
saved() {
  commands './backup.sh' | bash > "$work/said" 2>&1
  grep "$1" "$work/said"
  if grep 'is complete' "$work/said"; then fail "It is not complete"; fi
  for backup in "$PWD"/backups/20*; do :; done
  sleep 1
}
saved 'does NOT have the databases on your own PostgreSQL, and the data of your own Dependency-Track. Back'
test "$(ls "$backup")" = "$(printf 'last-start\nown\nsecrets\nversion')"
set_to VARDHALL_DEPENDENCY_TRACK_INSTALL true
refused 'No backup was made. VARDHALL_DEPENDENCY_TRACK_INSTALL in the file .env is not what the last ./start.sh used' ./backup.sh
set_to VARDHALL_DEPENDENCY_TRACK_INSTALL false

# A switch that is different from the last start. Then ./start.sh says which one, and where the data until now stay
other_switch() {
  running > "$work/before"
  cp last-start "$work/last-start"
  refused "VARDHALL_$1_INSTALL is $2 in the file .env now, and was not at the last start. The data until now stay in $3." ./start.sh
  running | same "$work/before" - "Something changed"
  same "$work/last-start" last-start "It was noted"
}
other_switch_after_down() {
  other_switch "$@"
  docker compose down 2> /dev/null
  other_switch "$@"
}
dependency_track_is() {
  if [ "$1" = included ]; then
    mv own/dependency-track "$work/kept-key"
    cp "$work/settings.json" own/dependency-track.json
    set_to VARDHALL_DEPENDENCY_TRACK_ADDRESS ''
    set_to VARDHALL_DEPENDENCY_TRACK_DESTINATIONS external,mirror.example.com
    set_to VARDHALL_DEPENDENCY_TRACK_INSTALL true
  else
    mv "$work/kept-key" own/dependency-track
    rm own/dependency-track.json
    set_to VARDHALL_DEPENDENCY_TRACK_ADDRESS https://dependency-track.example.com:18448
    set_to VARDHALL_DEPENDENCY_TRACK_DESTINATIONS ''
    set_to VARDHALL_DEPENDENCY_TRACK_INSTALL false
  fi
}
restore() {
  sed "s#^folder=.*#folder=$1#" "$work/restore.sh" | bash > "$work/said" 2>&1 || {
    cat "$work/said"
    fail "The restore of $1"
  }
}
project_here() { test "$(sql dtrack "SELECT count(*) FROM \"PROJECT\" WHERE \"NAME\" LIKE '%shop-cart' AND \"VERSION\" = '$1'")" = 1 || fail "The included Dependency-Track has no shop-cart $1"; }
people='SELECT "Id", "UserName" FROM accounts ORDER BY 1'

step "PostgreSQL is the included one again, with other data"
mv own/postgresql "$work/kept-postgresql"
set_to VARDHALL_POSTGRESQL_INSTALL true
other_switch POSTGRESQL true 'your own PostgreSQL'
time ./start.sh change 2> /dev/null
refused '.env says the same as at the last start' ./start.sh change
test -z "$(docker compose ps --all --quiet dependency-track trust tables registries prepare)" || fail "The included Dependency-Track is there"
test "$(xargs <<< "$(ls secrets)")" = 'dependency-track-database-password plugin.env vardhall-database-password'
first_visit
upload shop-cart-3.2.0.cdx.json registry.example.com/web/shop-cart 3.2.0
project_there other 3.2.0
sql vardhall "$people" > "$work/people"
saved 'does NOT have the data of your own Dependency-Track. Back'
restore "$backup"
sql vardhall "$people" | same "$work/people" - "The accounts are different"
# Somebody starts it without ./start.sh, and then goes back
set_to VARDHALL_POSTGRESQL_INSTALL false
if docker compose up --detach 2> /dev/null; then fail "It started without ./start.sh"; fi
set_to VARDHALL_POSTGRESQL_INSTALL true
./start.sh > /dev/null 2>&1
sql vardhall "$people" | same "$work/people" - "The accounts are different"

step "The included Dependency-Track after your own, which never had its secrets"
dependency_track_is included
other_switch_after_down DEPENDENCY_TRACK true 'your own Dependency-Track'
from_now
./start.sh change 2> /dev/null
says registries 'Only the registries of the settings can be on'
test "$(ls secrets | wc -l)" = 5
upload shop-cart-3.1.0.cdx.json registry.example.com/web/shop-cart 3.1.0
project_here 3.1.0

step "The data go to your own PostgreSQL, with the commands of the wiki"
# The commands for one database, with the names of this test. The first argument is the folder
client() {
  {
    echo "folder=$1"
    commands 'client()' | sed "/^folder=/d; s/--tty/--env PGPASSWORD --add-host postgresql.example.com:$address/; s/port=5432/port=18447/; s/user=vardhall/user=$4/; s/postgresql\.crt/ca.crt/"
    commands "client $2" | sed "s/vardhall/$3/g"
  } > "$work/client.sh"
  PGPASSWORD=$password bash -e "$work/client.sh"
}
docker compose stop proxy 2> /dev/null
commands './backup.sh' | bash | grep 'is complete'
for backup in "$PWD"/backups/20*; do :; done
docker compose stop 2> /dev/null
sql_there postgres 'DROP DATABASE vardhall WITH (FORCE)' > /dev/null
sql_there postgres 'CREATE DATABASE vardhall OWNER vh_account' > /dev/null
client "$backup" pg_restore vardhall vh_account
client "$backup" pg_restore dtrack dt_account
mv "$work/kept-postgresql" own/postgresql
cp "$work"/kept/* own/postgresql
set_to VARDHALL_POSTGRESQL_INSTALL false
other_switch_after_down POSTGRESQL false "the volume ${three}_database"
from_now
./start.sh change 2> /dev/null
says registries 'Only the registries of the settings can be on'
test "$(sql_there dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
test -z "$(docker compose ps --all --quiet database databases)" || fail "The included PostgreSQL is there"
sql_there vardhall "$people" | same "$work/people" - "The accounts are different"
project_there dtrack 3.1.0
encrypted vh_account
encrypted dt_account
# The secrets belong to the data, with and without containers
mv secrets/secret-store-key "$work/secret"
refused 'The file secrets/secret-store-key is missing, but it belongs to the data' ./start.sh
docker compose down 2> /dev/null
refused 'The file secrets/secret-store-key is missing, but it belongs to the data' ./start.sh
test ! -e secrets/secret-store-key
mv "$work/secret" secrets/secret-store-key
./start.sh > /dev/null 2>&1
docker compose restart > /dev/null 2>&1
for _ in $(seq 60); do
  if upload shop-cart-3.2.0.cdx.json registry.example.com/web/shop-cart 3.2.0 2> /dev/null; then break; fi
  sleep 3
done
project_there dtrack 3.2.0
# A restore into the same address, of a database with a registry that is on
docker compose stop > /dev/null 2>&1
sql_there dtrack "UPDATE \"REPOSITORY\" SET \"ENABLED\" = true WHERE \"IDENTIFIER\" = 'nuget-gallery'" > /dev/null
from_now
./start.sh > /dev/null 2>&1
says registries NUGET/nuget-gallery
test "$(sql_there dtrack 'SELECT count(*) FROM "REPOSITORY" WHERE "ENABLED"')" = 0
saved 'does NOT have the databases on your own PostgreSQL. Back'
accounts | same "$work/accounts" - "The accounts or databases were changed"

step "The data come back to the included PostgreSQL, with the commands of the wiki"
docker compose down 2> /dev/null
mv own/postgresql "$work/kept-postgresql"
set_to VARDHALL_POSTGRESQL_INSTALL true
other_switch POSTGRESQL true 'your own PostgreSQL'
./start.sh change > /dev/null 2>&1
docker compose stop proxy 2> /dev/null
commands './backup.sh' | bash | grep 'is complete'
for backup in "$PWD"/backups/20*; do :; done
cp -r "$backup" backups/way-back
rm backups/way-back/{vardhall,dtrack}.dump
client backups/way-back pg_dump vardhall vh_account
client backups/way-back pg_dump dtrack dt_account
restore backups/way-back
sql vardhall "$people" | same "$work/people" - "The accounts are different"
project_here 3.2.0
test "$(sql dtrack "SELECT count(*) FROM pg_tables WHERE schemaname = 'public' AND tableowner <> 'dtrack'")" = 0
upload shop-cart-3.1.0.cdx.json registry.example.com/web/shop-cart 3.1.0

step "Dependency-Track is your own again"
dependency_track_is own
other_switch_after_down DEPENDENCY_TRACK false "the volume ${three}_database"
./start.sh change > /dev/null 2>&1
sql vardhall "$people" | same "$work/people" - "The accounts are different"
upload shop-cart-3.1.0.cdx.json registry.example.com/web/shop-cart 3.1.0
project_there other 3.1.0
other_state | same "$work/other-state" - "The other Dependency-Track was changed"
# A backup that was made with the other value
sed "s#^folder=.*#folder=$backup#" "$work/restore.sh" > "$work/refused.sh"
refused 'VARDHALL_DEPENDENCY_TRACK_INSTALL=true' bash "$work/refused.sh"
sql vardhall "$people" | same "$work/people" - "The accounts are different"
# Not needed now, but it still belongs to the data in the volume
rm secrets/secret-store-key
./start.sh > /dev/null 2>&1
dependency_track_is included
refused 'The file secrets/secret-store-key is missing, but it belongs to the data' ./start.sh change

step "Everything is right"
