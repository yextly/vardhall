#!/usr/bin/env bash
# Makes <folder>/vardhall-<version>.tgz. The version of the chart is also the one of its images
#   package-chart.sh 1.2.3 out
set -euo pipefail

cd "$(dirname "$0")/.."
mkdir -p "$2"
helm package charts/vardhall --version "$1" --app-version "$1" --destination "$2"
