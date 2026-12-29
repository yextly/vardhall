#!/usr/bin/env bash
# Tests scripts/check-version.sh in an empty repository with invented tags
set -euo pipefail

script=$(cd "$(dirname "$0")/../.." && pwd)/scripts/check-version.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
git init -q
git -c user.name=test -c user.email=test@example.com commit -q --allow-empty -m test

failures=0

# expect <accepted|refused> <version> <last release> <tags>...
expect() {
  local expected=$1 version=$2 last=$3 actual=accepted tag
  shift 3
  git tag --list | xargs -r git tag -d > /dev/null
  for tag in "$@"; do git tag "$tag"; done
  bash "$script" "$version" "$last" 2> /dev/null || actual=refused
  if [ "$actual" != "$expected" ]; then
    echo "$version after release $last with tags $*: $actual, expected $expected" >&2
    failures=$((failures + 1))
  fi
}

expect accepted 0.1.1 0.1.0 v0.1.0
expect accepted 0.2.0 0.1.0 v0.1.0
expect accepted 1.0.0 0.1.0 v0.1.0
expect accepted 0.10.0 0.9.0 v0.9.0
expect refused 0.1.0 0.1.0 v0.1.0
expect refused 0.0.9 0.1.0 v0.0.8 v0.1.0
expect refused 0.3.0 0.1.0 v0.1.0
expect refused 2.0.0 0.1.0 v0.1.0
expect refused 0.02.0 0.1.0 v0.1.0
expect refused 0.2.0 0.1.0

# The workflow runs when the tag of the new version already exists
expect accepted 0.2.0 0.1.0 v0.1.0 v0.2.0
expect refused 2.0.0 0.1.0 v0.1.0 v2.0.0

# A failed release and a mistyped tag do not block the next version
expect accepted 0.2.1 0.1.0 v0.1.0 v0.2.0
expect accepted 0.2.0 0.1.0 v0.1.0 v2.0.0
expect accepted 0.2.0 0.1.0 v0.08.0 v0.1.0
expect refused 0.1.9 0.1.0 v0.1.0 v0.1.010
expect refused 0.9.1 0.8.0 v0.8.0 v0.9.0-rc1

if [ "$failures" -gt 0 ]; then exit 1; fi
echo "All cases passed"
