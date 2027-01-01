#!/usr/bin/env bash
# Says which of the two slow checks a pull request needs. Each of them installs Vardhall in an environment of its own
#   find-slow-checks.sh <commit before> <commit after>
# Writes "chart=true" or "chart=false", and the same for "compose". Only the files of an installation count, and not the code, because
# nearly every change has code. Both checks run in the night after a merge, and for a release. When nobody knows what changed, both are needed
set -euo pipefail

chart=false
compose=false

# A name with other letters than English ones would be in quotes
if files=$(git -c core.quotePath=false diff --name-only --no-renames "$1" "$2" --); then
  while IFS= read -r file; do
    case "$file" in
      # Both tests use its invented data
      tests/chart/cluster/*) chart=true compose=true ;;
      charts/* | tests/chart/* | scripts/*chart*) chart=true ;;
      # The test runs the commands of this page
      docs/wiki/One-server.md) compose=true ;;
      tests/compose/* | scripts/*compose*) compose=true ;;
      # The test of the chart uses the scripts of the trial
      compose/* | config/* | src/*/Dockerfile | .dockerignore) chart=true compose=true ;;
      .github/workflows/installation.yaml | scripts/find-slow-checks.sh) chart=true compose=true ;;
    esac
  done <<< "$files"
else
  echo "Nobody knows what changed, so both are needed" >&2
  chart=true
  compose=true
fi

echo "chart=$chart"
echo "compose=$compose"
