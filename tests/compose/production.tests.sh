#!/usr/bin/env bash
# Installs compose/production with invented data, makes a backup, and restores it in an empty place. It needs docker, openssl, curl and jq,
# and the ports 80, 443, 18443 and 18444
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
helpers=(vh-compose-mirror vh-compose-acme vh-compose-tools vh-compose-listener)
bridges=(vh-compose-delivered vh-compose-plain)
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
  for project in "$one" "$two"; do
    docker ps --all --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker rm --force --volumes > /dev/null
    docker network ls --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker network rm > /dev/null
    docker volume ls --quiet --filter "label=com.docker.compose.project=$project" | xargs -r docker volume rm > /dev/null
  done
}
finish() {
  local status=$?
  if [ "$status" -ne 0 ]; then
    step "Failed. What the parts say"
    docker ps --all --format 'table {{.Names}}\t{{.Status}}' || true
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
time ./start.sh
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
# Somebody who starts it before the secrets are back gets others, and has to begin again
mv secrets "$work/secrets"
./start.sh database > /dev/null 2>&1
rm -r secrets
mv "$work/secrets" secrets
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

step "Everything is right"
