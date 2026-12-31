#!/usr/bin/env bash
# Tests scripts/find-chart.sh with an invented registry instead of curl
set -euo pipefail

script=$(cd "$(dirname "$0")/../.." && pwd)/scripts/find-chart.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"

cat > "$work/bin/curl" <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
address=${!#}
printf '%s\n' "$*" >> "$WORK/arguments"
input=$(cat)
if [[ $address == "https://ghcr.io/token?service=ghcr.io&scope=repository:contoso/charts/vardhall:pull" ]]; then
  [ "$input" = "Authorization: Basic $(printf 'token:s3cret' | base64 -w 0)" ] || { printf '{}\n401'; exit; }
  printf '{ "token": "a-token" }\n%s' "$TOKEN_STATUS"
elif [[ $address == */v2/contoso/charts/vardhall/manifests/1.2.3 ]]; then
  if [[ $address == https://* ]] && [[ $input != *"Authorization: Bearer a-token"* ]]; then printf 401; else printf '%s' "$STATUS"; fi
else
  printf 500
fi
FAKE
chmod +x "$work/bin/curl"
export PATH="$work/bin:$PATH" WORK=$work

failures=0

# expect <case> <exit code> <a part of the output> <secret> <status of the sign-in> <status of the version> [registry]
expect() {
  local name=$1 expected=$2 text=$3 code=0 output
  output=$(GH_TOKEN=$4 TOKEN_STATUS=$5 STATUS=$6 bash "$script" "${7:-https://ghcr.io}" contoso/charts/vardhall 1.2.3 2>&1) || code=$?
  if [ "$code" != "$expected" ] || [[ $output != *"$text"* ]]; then
    echo "$name: exit code $code, expected $expected, with: $output" >&2
    failures=$((failures + 1))
  fi
}

expect "another version is published" 0 "" s3cret 200 404
expect "this version is published" 3 "contoso/charts/vardhall:1.2.3 is already published" s3cret 200 200
expect "there is no package before the first release" 0 "does not exist yet" s3cret 403 500
expect "the account is not accepted" 1 "Cannot sign in to https://ghcr.io (HTTP 401)" wrong 200 404
expect "the sign-in does not work" 1 "Cannot sign in to https://ghcr.io (HTTP 503)" s3cret 503 404
expect "the registry does not work" 1 "Cannot check contoso/charts/vardhall:1.2.3 (HTTP 503)" s3cret 200 503
expect "the registry says no" 1 "(HTTP 403)" s3cret 200 403
expect "a registry without accounts" 3 "is already published" "" 500 200 http://localhost:5000

if grep -qE "s3cret|a-token|$(printf 'token:s3cret' | base64 -w 0)" "$work/arguments"; then
  echo "A secret is in the arguments of a command" >&2
  failures=$((failures + 1))
fi

if [ "$failures" -gt 0 ]; then exit 1; fi
echo "All cases passed"
