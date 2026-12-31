#!/usr/bin/env bash
# Renders the chart with good and wrong values. It needs helm and kubeconform, and no cluster
set -euo pipefail

here=$(cd "$(dirname "$0")" && pwd)
chart=$here/../../charts/vardhall
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
# A fixed commit of the schemas
schemas='https://raw.githubusercontent.com/yannh/kubernetes-json-schema/d1c4696e4196b30341bd6831f1eaead0585ce936/{{.NormalizedKubernetesVersion}}-standalone{{.StrictSuffix}}/{{.ResourceKind}}{{.KindSuffix}}.json'
failures=0

fail() {
  echo "FAILED: $1"
  failures=$((failures + 1))
}

minimal=$here/minimal.yaml

render_as() {
  local release=$1
  shift
  helm template "$release" "$chart" --namespace vardhall --values "$minimal" "$@"
}
render() { render_as vardhall "$@"; }

expect_text() {
  grep -qF -- "$2" "$1" || fail "$(basename "$1") does not have: $2"
}

expect_no_text() {
  if grep -qF -- "$2" "$1"; then
    fail "$(basename "$1") has: $2"
  fi
}

# The first argument is what the message has to name
expect_refused() {
  local name=$1 status=0
  shift
  render "$@" > "$work/refused.yaml" 2> "$work/message.txt" || status=$?
  if [ "$status" -eq 0 ]; then
    fail "accepted: $*"
  elif [ -s "$work/refused.yaml" ] || ! grep -qF -- "$name" "$work/message.txt"; then
    fail "the message for $* does not name $name: $(cat "$work/message.txt")"
  else
    echo "refused: $* ($(grep -F -- "$name" "$work/message.txt" | head -1))"
  fi
}

for values in minimal full; do
  helm lint --strict "$chart" --values "$here/minimal.yaml" --values "$here/$values.yaml"
  render --values "$here/$values.yaml" > "$work/$values.yaml"
  render --values "$here/$values.yaml" | cmp - "$work/$values.yaml" || fail "two renderings of $values.yaml differ"
  kubeconform -strict -summary -kubernetes-version 1.37.0 -schema-location "$schemas" "$work/$values.yaml"
done

expect_text "$work/minimal.yaml" '- --plugins=http://vardhall-dependency-track-plugin:8080,http://vardhall-end-of-life-plugin:8080,http://vardhall-fixed-versions-plugin:8080,http://vardhall-kubernetes-plugin:8080'
expect_text "$work/minimal.yaml" '- --AllowedHosts=vardhall.example.com'
expect_text "$work/minimal.yaml" '- --proxy-network=192.0.2.0/24'
for option in \
  --kubernetes-version=1.30 --audit-days=365 --false-alarms:ubuntu-fixed=count --false-alarms:dotnet-previews=off \
  --support-dates=/support-dates/support-dates.json --rules-directory=/rules \
  --endoflife-date=https://mirror.example.com/products.json --list=https://mirror.example.com/versions.yaml \
  --ubuntu-releases=noble,resolute --dotnet-releases=10.0,11.0 \
  --ubuntu-security=https://mirror.example.com/oval/ --dotnet-metadata=https://mirror.example.com/dotnet/ \
  --dependency-track=http://dependency-track.sources:8080; do
  expect_text "$work/full.yaml" "- $option"
done
expect_text "$work/full.yaml" 'image: "registry.example.com/mirror/vardhall-fixed-versions-plugin:1.2.3"'

render --set plugins.endOfLife.enabled=false,plugins.fixedVersions.enabled=false,plugins.kubernetes.enabled=false > "$work/fewer.yaml"
expect_text "$work/fewer.yaml" '- --plugins=http://vardhall-dependency-track-plugin:8080'
for part in end-of-life fixed-versions kubernetes-plugin; do
  expect_no_text "$work/fewer.yaml" "$part"
done

# Rules and Ingress. The first argument is a kind, and the second one how many there are
expect_count() {
  local count
  count=$(grep -c "^kind: $1\$" "$3" || true)
  [ "$count" = "$2" ] || fail "$(basename "$3") has $count of $1, not $2"
}
expect_count NetworkPolicy 5 "$work/minimal.yaml"
expect_count NetworkPolicy 2 "$work/fewer.yaml"
expect_count Ingress 0 "$work/minimal.yaml"
expect_count Ingress 1 "$work/full.yaml"
for text in 'secretName: "vardhall-tls"' 'nginx.org/client-max-body-size: 30m' 'cidr: 192.0.2.10/32' 'cidr: 192.0.2.20/32' 'kubernetes.io/metadata.name: ingress'; do
  expect_text "$work/full.yaml" "$text"
done
# The proxy that is named, in place of the networks
expect_no_text "$work/full.yaml" 'cidr: "192.0.2.0/24"'
expect_text "$work/minimal.yaml" 'cidr: "192.0.2.0/24"'
# Addresses that nobody answers in the test cluster, so only this shows that they are excluded
for network in 0.0.0.0/8 10.0.0.0/8 100.64.0.0/10 127.0.0.0/8 168.63.129.16/32 169.254.0.0/16 172.16.0.0/12 192.0.0.0/24 192.168.0.0/16 198.18.0.0/15 224.0.0.0/3; do
  [ "$(grep -cF -- "- $network" "$work/minimal.yaml")" = 3 ] || fail "$network is not excluded for three plugins"
done
expect_text "$work/minimal.yaml" 'cidr: 169.254.10.0/24'
# A list replaces the default
expect_no_text "$work/full.yaml" 'cidr: 0.0.0.0/0'
render --set networkPolicies.enabled=false --set-json networkPolicies.dependencyTrack=[] > "$work/open.yaml"
expect_count NetworkPolicy 0 "$work/open.yaml"
expect_refused dependencyTrack --set-json networkPolicies.dependencyTrack=[]
expect_refused dependencyTrack --set-json 'networkPolicies.dependencyTrack=[{"ports":[{"port":8080}]}]'
for part in internet dns; do
  expect_refused "$part" --set-json "networkPolicies.$part=[{\"ports\":[{\"port\":53}]}]"
done
for part in dependencyTrack database internet dns; do
  for rule in '{}' '{"to":[{"podSelector":{}}]}' '{"to":[{"podSelector":{}}],"ports":[]}' '{"to":[{"podSelector":{}}],"ports":[{"port":null}]}' '{"to":[{"podSelector":{}}],"ports":[{"protocol":"TCP"}]}' '{"to":[{"podSelector":{}}],"ports":[{"port":0}]}'; do
    expect_refused "$part" --set-json "networkPolicies.$part=[$rule]"
  done
done
expect_refused dns --set-json networkPolicies.dns=[]
expect_refused internet --set-json 'networkPolicies.internet=[{"to":[],"ports":[{"port":443}]}]'
expect_refused database --set-json networkPolicies.database=[]
render --set-json networkPolicies.internet=[] > /dev/null || fail "no internet at all was refused"

# The names of releases. YAML reads the first three as something else than text
for release in no on y; do
  render_as "$release" > "$work/$release.yaml"
  kubeconform -strict -kubernetes-version 1.37.0 -schema-location "$schemas" "$work/$release.yaml" || fail "a release cannot have the name $release"
  expect_text "$work/$release.yaml" "app.kubernetes.io/instance: \"$release\""
done
longest=$(printf 'a%.0s' {1..29})
render_as "$longest" > "$work/long.yaml"
if grep -E '^  name: .{64,}' "$work/long.yaml"; then
  fail "a name is too long"
fi
for release in "a$longest" 123 my.release; do
  if render_as "$release" > /dev/null 2> "$work/message.txt" || ! grep -qF "The name \"$release-vardhall\"" "$work/message.txt"; then
    fail "the release name $release was not refused: $(cat "$work/message.txt")"
  fi
done

# Required values. The first argument removes one from minimal.yaml, and the second is what the message names
expect_missing() {
  minimal=$work/missing.yaml
  sed "$1" "$here/minimal.yaml" > "$minimal"
  if cmp -s "$minimal" "$here/minimal.yaml"; then
    fail "nothing is missing after $1"
  fi
  expect_refused "$2"
  minimal=$here/minimal.yaml
}
expect_missing '/^host:/d' /host
expect_missing '/^proxyNetworks:/d' /proxyNetworks
expect_missing '/address:/d' /dependencyTrack/address
for part in postgresql dependencyTrack pluginKey; do
  expect_missing "/^$part:/,/existingSecret:/{/existingSecret:/d}" "$part"
  expect_missing "/^$part:/,/existingSecret:/d" "/$part/existingSecret"
done

# Unsafe ones
for host in '' '*' '*.example.com' 'https://vardhall.example.com' 'vardhall.example.com:443' 'a.example.com;b.example.com'; do
  expect_refused host --set-string "host=$host"
done
for network in 0.0.0.0/0 10.0.0.0/7 999.1.1.1/24 192.0.2.256/24 192.0.2.1 proxy.example.com ::/0 ::/8 0::/8 ::ffff:0:0/96 1::/8 \
  fd00:1:2/64 2001:::::/32 fd00::1::/64 fd00:1:2:3:4:5:6:7:8/64 fd00:1:2:3:4:5:6:7::/64 fd00:1:2:3:4:5:6:/64 fd00:12345::/64; do
  expect_refused proxyNetworks --set "proxyNetworks[0]=$network"
done
for network in 10.0.0.0/8 192.0.2.255/32 2001:db8::/64 fd00::/8 2001:db8:1:2:3:4:5:6/128 fd00:1:2:3:4:5:6::/112 fd00::1:2:3:4:5:6/128 fd00:1::2:3/64; do
  render --set "proxyNetworks[0]=$network" > /dev/null || fail "$network was refused"
done
expect_refused testMode --set hub.testMode=true
expect_refused signIn --set hub.signIn=none
expect_refused replicas --set hub.replicas=2

# Where somebody could type a password, the message has the name and not the value
expect_hidden() {
  expect_refused "$1" --set-string "$1=$2"
  if grep -qF -e invented -e "$2" "$work/message.txt"; then
    fail "the message for $1 has the value"
  fi
}
for name in dependencyTrack.address plugins.endOfLife.source plugins.fixedVersions.ubuntuSource plugins.fixedVersions.dotnetSource plugins.kubernetes.source; do
  expect_hidden "$name" http://name:invented@dt.example.com:8080
done
for address in dt.example.com:8080 http://dt:99999 http://dt:0 http://dt: ftp://dt 'http://dt?key=invented'; do
  expect_hidden dependencyTrack.address "$address"
done
for address in http://dt http://dt:65535 https://dt.example.com/base 'http://[2001:db8::1]:8080'; do
  render --set-string "dependencyTrack.address=$address" > /dev/null || fail "$address was refused"
done
for part in postgresql dependencyTrack pluginKey; do
  expect_hidden "$part.existingSecret" 'Host=database;Password=invented'
done
expect_hidden ingress.tlsSecret 'Host=database;Password=invented'
expect_hidden 'image.pullSecrets' '{name:invented}'
for registry in https://docker.io/yextly name:invented@registry.example.com mirror.example.com/ registry.example.com:99999/mirror; do
  expect_hidden image.registry "$registry"
done
render --set image.registry=registry.example.com:5000/a/b > /dev/null || fail "a registry with a port was refused"

# Null removes a default
for name in image image.registry image.tag image.pullSecrets certificates certificates.configMap nodeSelector \
  hub hub.kubernetesVersion hub.auditDays hub.falseAlarms hub.falseAlarms.ubuntuFixed hub.falseAlarms.dotnetPreviews hub.supportDates hub.rules hub.resources \
  plugins plugins.dependencyTrack plugins.endOfLife plugins.endOfLife.enabled plugins.endOfLife.source plugins.endOfLife.resources \
  plugins.fixedVersions plugins.fixedVersions.ubuntuReleases plugins.kubernetes plugins.kubernetes.enabled \
  ingress ingress.annotations ingress.tlsSecret networkPolicies networkPolicies.enabled networkPolicies.proxy networkPolicies.internet networkPolicies.dns; do
  expect_refused "missing property '${name##*.}'" --set "$name=null"
done

# Secrets as values
expect_refused connection --set postgresql.connection=invented
expect_refused password --set postgresql.password=invented
expect_refused reading-key --set dependencyTrack.reading-key=invented
expect_refused key --set pluginKey.key=invented
expect_refused pluginKey --set pluginKey=invented

# Typing errors
expect_refused hosts --set hosts=vardhall.example.com
expect_refused enable --set plugins.kubernetes.enable=false
expect_refused kubernetesVersion --set-json hub.kubernetesVersion=1.3
expect_refused auditDays --set hub.auditDays=0
expect_refused ubuntuFixed --set hub.falseAlarms.ubuntuFixed=none

if [ "$failures" -gt 0 ]; then
  echo "$failures checks failed"
  exit 1
fi
echo "All checks passed"
