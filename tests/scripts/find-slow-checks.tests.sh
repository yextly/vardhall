#!/usr/bin/env bash
# Tests scripts/find-slow-checks.sh in an empty repository with invented changes
set -euo pipefail

script=$(cd "$(dirname "$0")/../.." && pwd)/scripts/find-slow-checks.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
git init -q
commit() { git -c user.name=test -c user.email=test@example.com commit -q --allow-empty -m test; }
commit
start=$(git rev-parse HEAD)

failures=0

# expect <chart> <compose> <changed files>...
expect() {
  local expected="chart=$1 compose=$2" actual file
  shift 2
  git checkout -q --detach "$start"
  for file in "$@"; do
    mkdir -p "$(dirname "$file")"
    echo test > "$file"
  done
  git add --all
  commit
  actual=$(bash "$script" "$start" HEAD | paste -sd ' ')
  if [ "$actual" != "$expected" ]; then
    echo "$*: $actual, expected $expected" >&2
    failures=$((failures + 1))
  fi
}

expect false false
expect false false README.md docs/wiki/Hub.md
expect false false src/Hub/Program.cs src/Collector/Environments/LinkCommand.cs tests/Hub.Tests/PluginTests.cs Directory.Packages.props
expect true false charts/vardhall/values.yaml
expect true false charts/vardhall/files/città.sh
expect true false tests/chart/install.tests.sh
expect true false scripts/push-chart.sh
expect false true tests/compose/production.tests.sh
expect false true scripts/package-compose.sh
expect false true docs/wiki/One-server.md
expect true true tests/chart/cluster/rules.json
expect true true charts/vardhall/values.yaml tests/compose/production.tests.sh
expect true true compose/production/compose.yaml
expect true true config/dependency-track.json
expect true true src/Hub/Dockerfile
expect true true .github/workflows/installation.yaml
expect true true README.md compose/prepare.ps1 src/Hub/Program.cs

# A file that is gone or moved counts too
expect true false charts/vardhall/old.yaml
old=$(git rev-parse HEAD)
mkdir -p docs
git mv charts/vardhall/old.yaml docs/old.yaml
commit
[ "$(bash "$script" "$old" HEAD | head -1)" = "chart=true" ] || { echo "a moved file does not count" >&2; failures=$((failures + 1)); }

# The first push of a branch has no commit before it
unknown=$(bash "$script" 0000000000000000000000000000000000000000 HEAD 2> /dev/null | paste -sd ' ')
[ "$unknown" = "chart=true compose=true" ] || { echo "an unknown commit: $unknown" >&2; failures=$((failures + 1)); }

if [ "$failures" -gt 0 ]; then exit 1; fi
echo "All cases passed"
