#!/usr/bin/env bash
# Starts Vardhall, or brings it to what the files here say. It is safe to run again, and needed after each change of a file
#   start.sh              everything
#   start.sh database     only this part, and what it needs, for a restore. After it, Dependency-Track starts again only with ./start.sh
#   start.sh change       everything, after PostgreSQL or Dependency-Track became your own, or the included one again. See "Change it later" in the wiki
set -euo pipefail

cd "$(dirname "$0")"
# What this makes is only for its owner
umask 077

stop() {
  echo "$1" >&2
  exit 1
}

case $#${1:-} in
  0 | 1database | 1change) ;;
  *) stop "It is ./start.sh, ./start.sh database, or ./start.sh change" ;;
esac
what=${1:-}

exec 9< compose.yaml
flock --nonblock 9 || stop "Another ./start.sh or ./backup.sh runs here. Wait until it has ended."

[ -f .env ] || stop "The file .env is missing. Copy .env.example to .env, and fill in the first three settings."
# What is needed, and what is there
at_least() { [ "$(printf '%s\n' "$1" "${2#v}" | sort -V | head -1)" = "$1" ]; }
version=$(docker compose version --short) || stop "Docker with its Compose plugin is needed: https://docs.docker.com/engine/install/"
at_least 2.40.0 "$version" || stop "Docker Compose $version is too old. Version 2.40 or later is needed."
version=$(docker version --format '{{.Server.Version}}') || stop "Docker does not answer. The message above says why."
at_least 26.0.0 "$version" || stop "Docker $version is too old. Version 26 or later is needed."

export VARDHALL_STARTED_BY=start.sh
config=$(docker compose config) || stop "Nothing was changed. The message above says what to correct."
if [ -f version ] && ! grep -q "/vardhall-hub:$(cat version)\$" <<< "$config"; then
  stop "The files here are of version $(cat version), and .env has another one. Write VARDHALL_VERSION=$(cat version) into .env, or unpack the files of the other version."
fi

# The two switches, true or false. Compose refused everything else
switch() { sed -n "s/^ *$1: \"\(.*\)\"\$/\1/p" <<< "$config"; }
postgresql=$(switch VARDHALL_POSTGRESQL_INSTALL)
dependency_track=$(switch VARDHALL_DEPENDENCY_TRACK_INSTALL)
if [ "$what" = database ] && [ "$postgresql" = false ]; then
  stop "Nothing was changed. With VARDHALL_POSTGRESQL_INSTALL=false, only everything can be started: ./start.sh"
fi

project=$(sed -n 's/^name: //p' <<< "$config")
volume=$(docker volume ls --quiet --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.volume=database)
found=
if [ -n "$volume" ]; then
  found=$(docker compose run --rm -T look) || stop "Nothing was changed. The volume $volume cannot be read."
fi

# What the last start used, and which secrets there were. It decides what the data and the secrets belong to, also without containers
secrets=(vardhall-database-password dependency-track-database-password secret-store-key administrator.env plugin.env)
last=
if [ -e last-start ]; then
  last=$(cat last-start)
  [ -n "$last" ] || stop "Nothing was changed. The file last-start is empty. Restore it from a backup."
elif [ "$found" = data ]; then
  # A version without this file, which always included both
  last=$(printf '%s\n' VARDHALL_POSTGRESQL_INSTALL=true VARDHALL_DEPENDENCY_TRACK_INSTALL=true "${secrets[@]}")
fi
used() { grep -qxF "$1" <<< "$last"; }
changes=
changed() {
  if [ -n "$last" ] && ! used "$1=$2"; then
    changes+="$1 is $2 in the file .env now, and was not at the last start. The data until now stay in $3.
"
  fi
}
place="the volume ${volume:-${project}_database}"
used VARDHALL_POSTGRESQL_INSTALL=true || place="your own PostgreSQL"
changed VARDHALL_POSTGRESQL_INSTALL "$postgresql" "$place"
used VARDHALL_DEPENDENCY_TRACK_INSTALL=true || place="your own Dependency-Track"
changed VARDHALL_DEPENDENCY_TRACK_INSTALL "$dependency_track" "$place"
if [ -n "$changes" ] && [ "$what" != change ]; then
  stop "Nothing was changed.
${changes}Vardhall would go on with what the other one has, which can be none. To go back, correct .env.
To take the data along, see \"Change it later\" in the wiki, docs/wiki/One-server.md. It also says how to go on after that."
elif [ -z "$changes" ] && [ "$what" = change ]; then
  stop "Nothing was changed, because .env says the same as at the last start. Use ./start.sh"
fi

mkdir -p own/https own/certificates own/rules secrets given
if [ "$postgresql" = true ] && [ "$found" != data ] && [ -e secrets/vardhall-database-password ]; then
  echo "There are secrets but no data, so new, empty databases are made. For the data of a backup, see \"Backup and restore\" in the wiki"
fi
# Random letters and digits. The third argument stands before them
secret() {
  if [ ! -e "secrets/$1" ]; then
    ! used "$1" || stop "The file secrets/$1 is missing, but it belongs to the data that Vardhall has. Restore it from a backup."
    printf '%s%s\n' "${3:-}" "$2" > "secrets/$1.new"
    mv "secrets/$1.new" "secrets/$1"
    echo "Made secrets/$1"
  fi
}
random() { head -c 32 /dev/urandom | od -An -v -tx1 | tr -d ' \n'; }
secret plugin.env "$(random)" VARDHALL_PLUGIN_KEY=
if [ "$postgresql" = true ]; then
  secret vardhall-database-password "$(random)"
  secret dependency-track-database-password "$(random)"
fi
if [ "$dependency_track" = true ]; then
  secret administrator.env "$(random)" VARDHALL_DEPENDENCY_TRACK_PASSWORD=
  secret secret-store-key "$(head -c 32 /dev/urandom | base64)"
fi
chmod -R go= secrets own .env

# Compose does not look into these files, so a sum in a variable tells it when a part has to start again
sum() { { find "$@" -type f -exec sha256sum {} + 2> /dev/null || true; } | sort | sha256sum | cut -c 1-16; }
echo "GIVEN_PROXY=$(sum own/https files/Caddyfile)" > given/proxy.env
echo "GIVEN_CERTIFICATES=$(sum own/certificates)" > given/certificates.env
echo "GIVEN_DATABASE=$(sum own/postgresql)" > given/dependency-track.env
connection='Host=database;Database=vardhall;Username=vardhall;Passfile=/given/files/vardhall-database;Maximum Pool Size=50'
if [ "$postgresql" = false ]; then
  # The check below refuses a file that is missing, or has more than one line
  connection=$(head -n 1 own/postgresql/connection 2> /dev/null) || true
fi
echo "VARDHALL_DATABASE=$connection" > given/database.env
echo "GIVEN_HUB=$(sum own/support-dates.json)" > given/hub.env
# The hub refuses a file without dates, and complains about a directory without rules
if [ -e own/support-dates.json ]; then
  echo support-dates=/given/files/support-dates.json >> given/hub.env
fi
if compgen -G 'own/rules/*.json' > /dev/null; then
  echo rules-directory=/given/files/rules >> given/hub.env
fi

docker compose pull --quiet --policy missing || stop "Nothing was changed. The images cannot be downloaded."
docker compose run --rm check || stop "Nothing was changed."

# An older version must not work with the tables while they are updated, and must not see new package registries
wanted=$(docker compose config --images)
while read -r image; do
  if [ -n "$image" ] && ! grep -qxF "$image" <<< "$wanted"; then
    echo "Another version runs. Everything stops first"
    docker compose stop
    break
  fi
done <<< "$(docker compose ps --format '{{.Image}}')"

if [ "$what" = change ]; then
  docker compose down
fi
# From here on, the parts can write into what .env names, also when one of them fails
{
  echo "VARDHALL_POSTGRESQL_INSTALL=$postgresql"
  echo "VARDHALL_DEPENDENCY_TRACK_INSTALL=$dependency_track"
  for file in "${secrets[@]}"; do
    if [ -e "secrets/$file" ] || used "$file"; then echo "$file"; fi
  done
} > last-start.new
mv last-start.new last-start

docker compose rm --stop --force --volumes tables registries
docker compose run --rm forget || stop "The volume \"closed\" cannot be used. The message above says why."
only=()
if [ "$what" = database ]; then
  only=(database)
else
  # Its key is made again at each start
  docker compose rm --stop --force dependency-track-plugin
fi
if ! docker compose up --detach --wait --remove-orphans "${only[@]}"; then
  docker compose ps --all --format 'table {{.Service}}\t{{.Status}}'
  stop "Not everything started. This shows why, with the name of the part: docker compose logs --tail 50 <name>"
fi
[ "$what" != database ] || exit 0

# For Compose, a hub that ends right after its start runs
answers() { docker compose exec -T proxy sh -c 'wget -q -T 5 -O /dev/null --header "Host: $VARDHALL_HOST" http://hub:8080/health' 2> /dev/null; }
end=$((SECONDS + 60))
until answers; do
  if [ "$SECONDS" -ge "$end" ]; then
    docker compose logs --no-log-prefix --tail 20 hub >&2
    stop "The hub does not answer. Its last messages are above."
  fi
  sleep 2
done
echo "Vardhall runs"
if grep -q 'VARDHALL_CERTIFICATE: automatic' <<< "$config"; then
  echo "A new certificate needs about a minute. When a browser does not trust it after that, this says why: docker compose logs proxy"
fi
