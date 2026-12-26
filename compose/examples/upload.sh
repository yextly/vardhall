#!/bin/sh
# Uploads the invented SBOMs of this folder. It needs a key for uploading SBOMs in VARDHALL_HUB_KEY
set -e
upload() { vardhall upload --sbom "$1-$3.cdx.json" --name "$2" --version "$3" $4 --hub http://hub:8080; }
upload shop registry.example.com/web/shop 1.4.0
upload shop registry.example.com/web/shop 1.5.0 --latest
upload shop-cart shop-cart 3.1.0
upload shop-cart shop-cart 3.2.0 --latest
upload contoso-suite contoso-suite 7.0
upload contoso-suite contoso-suite 7.1 --latest
