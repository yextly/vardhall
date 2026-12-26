#!/bin/sh
# Marks what the invented environment uses. It needs a key for marking builds in use in VARDHALL_HUB_KEY
set -e
# An old file is not trusted, so this one is from now
mkdir /tmp/environments
sed "s/\"timestamp\": \".*\"/\"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"/" environments/contoso-test.cdx.json > /tmp/environments/contoso-test.cdx.json
vardhall mark --environments /tmp/environments --hub http://hub:8080
