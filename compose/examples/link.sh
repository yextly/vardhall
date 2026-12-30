#!/bin/sh
# Says what the invented environment runs. It needs a key for reporting what runs in VARDHALL_HUB_KEY
set -e
# An old file would look old on the pages, so this one is from now
sed "s/\"timestamp\": \".*\"/\"timestamp\": \"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"/" environments/contoso-test.cdx.json > /tmp/contoso-test.cdx.json
vardhall link environments/contoso/test --from /tmp/contoso-test.cdx.json --hub http://hub:8080
