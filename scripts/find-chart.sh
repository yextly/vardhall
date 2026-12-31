#!/usr/bin/env bash
# Fails if the version of a chart is already published: a released version is never overwritten.
#   find-chart.sh https://ghcr.io yextly/charts/vardhall 1.2.3
# Ends with 0 when it is not there, with 3 when it is, and with 1 when nobody knows.
# Needs GH_TOKEN for ghcr.io. A registry without accounts needs none
set -euo pipefail

registry=$1
repository=$2
version=$3
header="Accept: application/vnd.oci.image.manifest.v1+json"

# The secrets stay out of the arguments, which every process can read
if [ -n "${GH_TOKEN:-}" ]; then
  answer=$(curl -sS --retry 3 -w '\n%{http_code}' -H @- "$registry/token?service=${registry#*://}&scope=repository:$repository:pull" \
    <<< "Authorization: Basic $(printf 'token:%s' "$GH_TOKEN" | base64 -w 0)")
  case "${answer##*$'\n'}" in
    200) header+=$'\n'"Authorization: Bearer $(jq -er .token <<< "${answer%$'\n'*}")" ;;
    403)
      # GitHub says this for a package that does not exist, as before the first release. It also says it for one that this account may
      # not read, and then the account may not replace it either
      echo "$repository does not exist yet, or this account cannot see it" >&2
      exit 0
      ;;
    *) echo "Cannot sign in to $registry (HTTP ${answer##*$'\n'}), so nobody knows what is published" >&2; exit 1 ;;
  esac
fi

status=$(curl -sS --retry 3 -o /dev/null -w '%{http_code}' -H @- "$registry/v2/$repository/manifests/$version" <<< "$header")
case "$status" in
  404) ;;
  200) echo "$repository:$version is already published" >&2; exit 3 ;;
  *) echo "Cannot check $repository:$version (HTTP $status)" >&2; exit 1 ;;
esac
