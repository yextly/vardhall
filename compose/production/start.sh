#!/usr/bin/env bash
# Starts Vardhall, or brings it to what the files here say. It is safe to run again, and needed after each change of a file
#   start.sh              everything
#   start.sh database     only this part, and what it needs, for a restore. After it, Dependency-Track starts again only with ./start.sh
set -euo pipefail

cd "$(dirname "$0")"
# What this makes is only for its owner
umask 077

stop() {
  echo "$1" >&2
  exit 1
}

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

mkdir -p own/https own/certificates own/rules secrets given
project=$(sed -n 's/^name: //p' <<< "$config")
existing=$(docker volume ls --quiet --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.volume=database)
if [ -z "$existing" ] && [ -e secrets/vardhall-database-password ]; then
  echo "There are secrets but no data, so new, empty databases are made. For the data of a backup, see \"Backup and restore\" in the wiki"
fi
# Random letters and digits. The third argument stands before them
secret() {
  if [ ! -e "secrets/$1" ]; then
    [ -z "$existing" ] || stop "The file secrets/$1 is missing, but it belongs to the data in the volume $existing. Restore it from a backup."
    printf '%s%s\n' "${3:-}" "$2" > "secrets/$1.new"
    mv "secrets/$1.new" "secrets/$1"
    echo "Made secrets/$1"
  fi
}
random() { head -c 32 /dev/urandom | od -An -v -tx1 | tr -d ' \n'; }
secret vardhall-database-password "$(random)"
secret dependency-track-database-password "$(random)"
secret administrator.env "$(random)" VARDHALL_DEPENDENCY_TRACK_PASSWORD=
secret plugin.env "$(random)" VARDHALL_PLUGIN_KEY=
secret secret-store-key "$(head -c 32 /dev/urandom | base64)"
chmod -R go= secrets own .env

# Compose does not look into these files, so a sum in a variable tells it when a part has to start again
sum() { { find "$@" -type f -exec sha256sum {} + 2> /dev/null || true; } | sort | sha256sum | cut -c 1-16; }
echo "GIVEN_PROXY=$(sum own/https files/Caddyfile)" > given/proxy.env
echo "GIVEN_CERTIFICATES=$(sum own/certificates)" > given/certificates.env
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

docker compose rm --stop --force --volumes tables registries
docker compose run --rm forget || stop "The volume of the database cannot be used. The message above says why."
if [ $# -eq 0 ]; then
  # Its key is made again at each start
  docker compose rm --stop --force dependency-track-plugin
fi
if ! docker compose up --detach --wait --remove-orphans "$@"; then
  docker compose ps --all --format 'table {{.Service}}\t{{.Status}}'
  stop "Not everything started. This shows why, with the name of the part: docker compose logs --tail 50 <name>"
fi
[ $# -eq 0 ] || exit 0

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
