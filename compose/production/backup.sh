#!/usr/bin/env bash
# Makes a backup of the data, the secrets and the settings, in a new folder. It never changes or deletes an earlier one
#   backup.sh                     in the folder "backups"
#   backup.sh /mnt/safe/vardhall  in another one. Without a / at the start, it is below the folder of the caller
set -Eeuo pipefail

caller=$PWD
cd "$(dirname "$0")"
umask 077

exec 9< compose.yaml
flock --nonblock 9 || {
  echo "Another ./start.sh or ./backup.sh runs here. Wait until it has ended." >&2
  exit 1
}

# What the last ./start.sh used. Without the file, it was a version that always included both
last() {
  if [ -e last-start ]; then sed -n "s/^$1=//p" last-start; else echo true; fi
}
config=$(docker compose config)
for name in VARDHALL_POSTGRESQL_INSTALL VARDHALL_DEPENDENCY_TRACK_INSTALL; do
  grep "^ *$name: \"$(last "$name")\"\$" <<< "$config" > /dev/null || {
    echo "No backup was made. $name in the file .env is not what the last ./start.sh used. Write $(last "$name") there, and make the backup before the change" >&2
    exit 1
  }
done

parent=${1:-$PWD/backups}
[[ $parent = /* ]] || parent=$caller/$parent
folder=$parent/$(date +%Y-%m-%d-%H%M%S)
partial=$folder.partial
trap 'echo "This backup failed. $partial is not complete" >&2' ERR
mkdir -p "$parent"
# It fails when the folder is there
mkdir "$partial"

inside() { docker compose exec -T database "$@"; }
missing=
if [ "$(last VARDHALL_POSTGRESQL_INSTALL)" = true ]; then
  for database in vardhall dtrack; do
    inside pg_dump --format custom "$database" > "$partial/$database.dump"
    # Reads everything back, so a dump that is cut off is noticed
    test -s "$partial/$database.dump"
    inside pg_restore --file /dev/null < "$partial/$database.dump"
  done
else
  missing="the databases on your own PostgreSQL"
fi
if [ "$(last VARDHALL_DEPENDENCY_TRACK_INSTALL)" != true ]; then
  missing="${missing:+$missing, and }the data of your own Dependency-Track"
fi
cp -r .env secrets own "$partial"
for file in version last-start; do
  test ! -e "$file" || cp "$file" "$partial"
done
sync
test ! -e "$folder"
mv "$partial" "$folder"
trap - ERR
if [ -n "$missing" ]; then
  echo "The backup in $folder does NOT have $missing. Back that up yourself, at about the same time. The rest is there"
else
  echo "The backup in $folder is complete"
fi
