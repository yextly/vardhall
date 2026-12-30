#!/usr/bin/env bash
# Publishes the collector for each system to <output>, with its SBOM and the checksums.
# Needs Linux x64, because the collector just built writes the SBOMs.
set -euo pipefail

output=$1

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$output"

for runtime in linux-x64 linux-arm64 win-x64 osx-arm64; do
  dotnet publish src/Collector --runtime "$runtime" --output "$work/$runtime"
  "$work/linux-x64/vardhall" collect --dotnet "$work/$runtime" --out "$output/vardhall-$runtime.cdx.json"
done

cp "$work/linux-x64/vardhall" "$output/vardhall-linux-x64"
cp "$work/linux-arm64/vardhall" "$output/vardhall-linux-arm64"
cp "$work/osx-arm64/vardhall" "$output/vardhall-osx-arm64"
cp "$work/win-x64/vardhall.exe" "$output/vardhall-win-x64.exe"

cd "$output"
sha256sum vardhall-* > SHA256SUMS
