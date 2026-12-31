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

parent=${1:-$PWD/backups}
[[ $parent = /* ]] || parent=$caller/$parent
folder=$parent/$(date +%Y-%m-%d-%H%M%S)
partial=$folder.partial
trap 'echo "This backup failed. $partial is not complete" >&2' ERR
mkdir -p "$parent"
# It fails when the folder is there
mkdir "$partial"

inside() { docker compose exec -T database "$@"; }
for database in vardhall dtrack; do
  inside pg_dump --format custom "$database" > "$partial/$database.dump"
  # Reads everything back, so a dump that is cut off is noticed
  test -s "$partial/$database.dump"
  inside pg_restore --file /dev/null < "$partial/$database.dump"
done
cp -r .env secrets own "$partial"
test ! -e version || cp version "$partial"
sync
test ! -e "$folder"
mv "$partial" "$folder"
trap - ERR
echo "The backup in $folder is complete"
