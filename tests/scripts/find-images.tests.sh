#!/usr/bin/env bash
# Tests scripts/find-images.sh with an invented Docker Hub instead of curl
set -euo pipefail

script=$(cd "$(dirname "$0")/../.." && pwd)/scripts/find-images.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
mkdir -p bin src/Hub src/SomePlugin
touch src/Hub/Dockerfile src/SomePlugin/Dockerfile

cat > bin/curl <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
address=${!#}
printf '%s\n' "$*" >> "$WORK/arguments"
input=$(cat)
if [[ $address == */v2/auth/token ]]; then
  [ "$input" = "$(jq -n '{ identifier: "someone", secret: "s3cret" }')" ] || exit 22
  echo '{ "access_token": "a-token" }'
elif [ "$input" != "Authorization: Bearer a-token" ]; then
  # What a private image looks like without an account
  printf 404
elif [[ $address == */"$PUBLISHED" ]]; then
  printf '%s' "$STATUS"
else
  printf 404
fi
FAKE
chmod +x bin/curl
export PATH="$work/bin:$PATH" WORK=$work

failures=0

# expect <case> <exit code> <output or a part of the error> <secret> <published address> <status>
expect() {
  local name=$1 expected=$2 text=$3 code=0 output
  output=$(DOCKERHUB_USERNAME=someone DOCKERHUB_TOKEN=$4 PUBLISHED=$5 STATUS=$6 bash "$script" yextly 1.2.3 2>&1) || code=$?
  if [ "$code" != "$expected" ] || [[ $output != *"$text"* ]]; then
    echo "$name: exit code $code, expected $expected, with: $output" >&2
    failures=$((failures + 1))
  fi
}

expect "nothing is published" 0 "src/Hub/Dockerfile docker.io/yextly/vardhall-hub:1.2.3
src/SomePlugin/Dockerfile docker.io/yextly/vardhall-some-plugin:1.2.3" s3cret none 200
expect "a private image is published" 1 "yextly/vardhall-some-plugin:1.2.3 is already published" s3cret yextly/repositories/vardhall-some-plugin/tags/1.2.3 200
expect "Docker Hub says no" 1 "Cannot check yextly/vardhall-hub:1.2.3 (HTTP 403)" s3cret yextly/repositories/vardhall-hub/tags/1.2.3 403
expect "the account is not accepted" 1 "Cannot sign in" wrong none 200
expect "there is no account" 1 "Cannot sign in" "" none 200

if grep -qE 's3cret|a-token' "$work/arguments"; then
  echo "A secret is in the arguments of a command" >&2
  failures=$((failures + 1))
fi

if [ "$failures" -gt 0 ]; then exit 1; fi
echo "All cases passed"
