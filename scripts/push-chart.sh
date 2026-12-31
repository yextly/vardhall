#!/usr/bin/env bash
# Publishes the file of a chart, and reads it back. A second run with the same file changes nothing, and one with another file fails
#   push-chart.sh https://ghcr.io yextly/charts/vardhall 1.2.3 vardhall-1.2.3.tgz
# Needs what find-chart.sh needs, and an account for helm
set -euo pipefail

registry=$1
repository=$2
version=$3
file=$4
address=oci://${registry#*://}/$repository
options=()
if [[ $registry == http://* ]]; then
  options=(--plain-http)
fi

if [[ $address != */vardhall ]] || [ "$(basename "$file")" != "vardhall-$version.tgz" ]; then
  echo "$file does not belong to $address:$version" >&2
  exit 1
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
code=0
bash "$(dirname "$0")/find-chart.sh" "$registry" "$repository" "$version" || code=$?
case "$code" in
  0) helm push "$file" "${address%/*}" "${options[@]}" ;;
  3) echo "Looking whether it is the same file" ;;
  *) exit 1 ;;
esac

helm pull "$address" --version "$version" --destination "$work" "${options[@]}"
if ! cmp "$file" "$work/$(basename "$file")"; then
  echo "$address:$version is another file. It stays as it is. Use the next version" >&2
  exit 1
fi
echo "$address:$version is published"
