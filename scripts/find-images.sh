#!/usr/bin/env bash
# Prints "<dockerfile> <image>" for each src/<Name>/Dockerfile. SomeName becomes vardhall-some-name.
# Fails if an image is already published: a released version is never overwritten.
set -euo pipefail

namespace=$1
version=$2

shopt -s nullglob
for dockerfile in src/*/Dockerfile; do
  name=$(basename "$(dirname "$dockerfile")")
  name="vardhall-$(echo "$name" | sed 's/\([a-z]\)\([A-Z]\)/\1-\2/g' | tr '[:upper:].' '[:lower:]-')"
  status=$(curl -sS --retry 3 -o /dev/null -w '%{http_code}' \
    "https://hub.docker.com/v2/repositories/$namespace/$name/tags/$version")

  case "$status" in
    404) echo "$dockerfile docker.io/$namespace/$name:$version" ;;
    200) echo "$namespace/$name:$version is already published" >&2; exit 1 ;;
    *) echo "Cannot check $namespace/$name:$version (HTTP $status)" >&2; exit 1 ;;
  esac
done
