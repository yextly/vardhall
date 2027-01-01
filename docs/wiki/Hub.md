# Hub

The hub is the part of Vardhall that people and pipelines reach. It has the pages, the accounts and keys, and knows what is in use. The checking is done by [plugins](Plugins.md), and Dependency-Track is behind one of them.
Nobody else needs an address or a key of Dependency-Track, except for [`vardhall configure`](Commands.md#configure), and for whoever [ends a version line](Environment-SBOMs.md#what-stays-checked) there.

## Settings of Dependency-Track

[The recommended settings](../../config/dependency-track.json), which `vardhall configure` applies:

| Setting | Value | Why |
| --- | --- | --- |
| Package registries | None | They would receive the name of every package, the internal ones included |
| Analyzers | Only the internal one | The others send component names to outside services |
| Usage data | Off | |
| Vulnerability sources | NVD, and OSV for NuGet, npm and Ubuntu with aliases | NVD alone does not know packages by their name |
| Daily figures | Kept for 7 days | They are most of the storage. Trends are lost after that |
| Obsolete entries | Deleted after 30 days | See [what stays checked](Environment-SBOMs.md#what-stays-checked) |
| Policies | Three with the state "warn", and one with "info" | Dependency-Track shows a component it could not check like a safe one. The three report it. The fourth names what no public source can know, such as your own projects. [Bundles](Bundle-SBOMs.md) are left out, because their content has SBOMs of its own |

### Which packages are compared

**Only NuGet, npm and Ubuntu packages are compared by their name.** For others, such as Python or Debian, first add the ecosystem, such as `PyPI` or `Debian`, to `ecosystems` in the settings. Without it, little or nothing is found in them,
**and no page says that they were not checked.** The same is true for a package whose name is not the one that the source uses.

The other numbers of a vulnerability, such as GHSA for a CVE, are known only with `aliasSyncEnabled`, which these settings turn on.

## Upload without the command

A pipeline that cannot run `vardhall` sends the same requests itself, with a key for "Uploading SBOMs". It needs `curl` and `jq`.
**Nothing adds the missing names then,** so run [`vardhall enrich`](Commands.md#enrich) on the SBOM of a container, a server or a cluster first. Without it, problems are missed, and a cluster is refused:

```bash
hub=https://vardhall.example.com/api/v1/uploads
send() {
  curl --silent --show-error --fail-with-body --retry 5 --retry-connrefused -H "Authorization: Bearer $VARDHALL_HUB_KEY" -o answer.json "$@" \
    || { cat answer.json; exit 1; }
}

gzip -c app.cdx.json > app.cdx.json.gz
send -H "Content-Type: application/json" -H "Content-Encoding: gzip" --data-binary @app.cdx.json.gz "$hub?name=shop-service&version=1.4.0&latest=true"
id=$(jq -r .id answer.json)

# About ten minutes at most
for _ in $(seq 20); do
  send "$hub/$id?wait=30"
  state=$(jq -r .state answer.json)
  [ "$state" = Running ] || break
done
echo "$state"
[ "$state" = Completed ]
```

| Answer to the second request | Meaning |
| --- | --- |
| `{"state":"Running"}` | Not imported yet |
| `{"state":"Completed"}` | Imported |
| `{"state":"Failed"}` | Not imported. The log of Dependency-Track has the reason. Upload a valid SBOM under the same version, because an empty entry can be left, which looks safe |
| `403` | The key is for something else, or the id is not a complete one |
| `404` | There is no such upload, or its import ended too long ago. Dependency-Track forgets it after a day, unless it is set up otherwise |
| `424` | A plugin failed, and trying again does not help |
| `503` | A failure that can pass. Try again |

- `wait` is optional. The answer then comes at the end of the import, or after that many seconds, 30 at most
- For a container, `&contains=applications%2Fshop-cart%2F3.1.0` names an application inside, once for each. `notes` in the first answer then says where a bundle differs
- For a [VM](Commands.md#a-vm-has-no-version), leave out `version` and `latest`, and write `device` as the type of `metadata.component`. Syft writes `file` there
- Encode the name and the version for a URL, such as `%2F` for `/` and `%2B` for `+`
- Most errors have their cause in `reason`
- **Accepted is not imported.** Always ask for the state, and repeat an upload when the hub was not reachable

## Technology

C# on .NET 11 with PostgreSQL. The pages are Blazor WebAssembly in `src/Web.Client`, and `src/Hub` serves them. They load nothing from other servers, and the browser never gets a key or an address of a plugin.

## Planned

| What | How |
| --- | --- |
| Azure | A [platform](Plugins.md#a-platform-of-your-own). The services in use are read from Bicep, ARM and Terraform files, or from Azure with a role that only reads |
| Passkeys | They replace the authenticator app |
