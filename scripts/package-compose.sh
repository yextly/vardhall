#!/usr/bin/env bash
# Makes <folder>/vardhall-compose-<version>.tar.gz from compose/production. Its .env.example names the images of that version
#   package-compose.sh 1.2.3 out
set -euo pipefail

cd "$(dirname "$0")/.."
mkdir -p "$2"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# Only what is in Git, and not somebody's secrets
git ls-files -z compose/production | tar -c --null --files-from - --transform 's,^compose/production,vardhall-compose,' | tar -x -C "$work"
# There, the version belongs to the files of the release
sed -i '/^\/version$/d' "$work/vardhall-compose/.gitignore"
echo "$1" > "$work/vardhall-compose/version"
sed -i "s/^VARDHALL_VERSION=$/VARDHALL_VERSION=$1/" "$work/vardhall-compose/.env.example"
grep -qx "VARDHALL_VERSION=$1" "$work/vardhall-compose/.env.example"
chmod +x "$work"/vardhall-compose/*.sh
tar -czf "$2/vardhall-compose-$1.tar.gz" --owner=0 --group=0 --numeric-owner -C "$work" vardhall-compose
