#!/usr/bin/env bash
# Prints "<dockerfile> <image>" for each src/<Name>/Dockerfile. SomeName becomes vardhall-some-name.
# Fails if an image is already published: a released version is never overwritten.
# Needs DOCKERHUB_USERNAME and DOCKERHUB_TOKEN. Without an account, a private image looks as if it was not published.
set -euo pipefail

namespace=$1
version=$2

# The variables stay out of the arguments, which every process can read
if ! token=$(jq -n '{ identifier: env.DOCKERHUB_USERNAME, secret: env.DOCKERHUB_TOKEN }' \
  | curl -sS --fail --retry 3 -H "Content-Type: application/json" --data-binary @- https://hub.docker.com/v2/auth/token \
  | jq -er .access_token); then
  echo "Cannot sign in to Docker Hub with DOCKERHUB_USERNAME and DOCKERHUB_TOKEN, so nobody knows what is published" >&2
  exit 1
fi

shopt -s nullglob
for dockerfile in src/*/Dockerfile; do
  name=$(basename "$(dirname "$dockerfile")")
  name="vardhall-$(echo "$name" | sed 's/\([a-z]\)\([A-Z]\)/\1-\2/g' | tr '[:upper:].' '[:lower:]-')"
  status=$(curl -sS --retry 3 -o /dev/null -w '%{http_code}' -H @- \
    "https://hub.docker.com/v2/namespaces/$namespace/repositories/$name/tags/$version" <<< "Authorization: Bearer $token")

  case "$status" in
    404) echo "$dockerfile docker.io/$namespace/$name:$version" ;;
    200) echo "$namespace/$name:$version is already published" >&2; exit 1 ;;
    *) echo "Cannot check $namespace/$name:$version (HTTP $status)" >&2; exit 1 ;;
  esac
done
