#!/usr/bin/env bash
# Fails unless <version> is higher than <last-release>, and the next patch, minor or major version after a tag.
# Any tag counts: a failed release uses up its number, and a mistyped tag stays forever.
set -euo pipefail

version=$1
last=$2

if [ "$version" = "$last" ] || [ "$(printf '%s\n' "$version" "$last" | sort -V | tail -n 1)" != "$version" ]; then
  echo "$version is not higher than the last release, $last" >&2
  exit 1
fi

while IFS=. read -r major minor patch; do
  case "$version" in
    "$major.$minor.$((patch + 1))" | "$major.$((minor + 1)).0" | "$((major + 1)).0.0") exit 0 ;;
  esac
done < <(git tag --list | sed -nE 's/^v((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))$/\1/p')

echo "$version is not the next patch, minor or major version after any tag" >&2
exit 1
