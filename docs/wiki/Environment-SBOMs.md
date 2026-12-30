# Environment SBOMs

An environment SBOM says which containers run in an environment. You supply it, from your deployment configuration or your cluster. Vardhall never connects to either.

## The file

One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each environment, and one for each cluster. What all environments of a cluster share, such as the ingress, goes in the file of the cluster.

```json
{
  "bomFormat": "CycloneDX",
  "specVersion": "1.6",
  "serialNumber": "urn:uuid:3e671687-395b-41f5-a30f-a58921a69b79",
  "version": 1,
  "metadata": {
    "timestamp": "2026-01-31T22:00:00Z",
    "component": { "type": "platform", "bom-ref": "environment", "name": "contoso/test" },
    "properties": [
      { "name": "vardhall:environment:kind", "value": "environment" },
      { "name": "vardhall:environment:cluster", "value": "cluster-1" },
      { "name": "vardhall:gap", "value": "reports 1.4.0: the chart could not be read" }
    ]
  },
  "components": [
    {
      "type": "container",
      "bom-ref": "shop",
      "name": "registry.example.com/web/shop",
      "version": "1.4.0",
      "purl": "pkg:oci/shop@sha256%3A244fd47e07d1004f0aed9c156aa09083c82bf8944eceb67c946ff7430510a77b?repository_url=registry.example.com%2Fweb%2Fshop&tag=1.4.0"
    }
  ],
  "dependencies": [{ "ref": "environment", "dependsOn": ["shop"] }],
  "compositions": [{ "aggregate": "incomplete", "assemblies": ["environment"] }]
}
```

| Content | Field | Required |
| --- | --- | --- |
| Name, unique and stable | `metadata.component`, with type `platform` | Yes |
| When the list was made | `metadata.timestamp` | Yes |
| `environment` or `cluster` | Property `vardhall:environment:kind` | Yes |
| The cluster it runs on | Property `vardhall:environment:cluster` | For an environment on a cluster |
| Each container | `components`, with type `container`, the repository with its registry as `name`, and the tag as `version` | Yes |
| Digest of each container | `purl` of type `oci` | Recommended |
| What could not be read | One property `vardhall:gap` for each problem | When there is one |
| Whether the list is complete | `compositions`, as `complete` or `incomplete` | Yes |

It lists containers only. Their applications come from [the uploads of the containers](Commands.md#which-applications-are-inside-a-container) or from the [bundle SBOMs](Bundle-SBOMs.md).

## What `vardhall mark` does with it

[`vardhall mark`](Commands.md#mark) reads all files together. **Supply every environment.** Vardhall does not notice when one is missing that it never knew, and the containers that run only there can become inactive.

- **In use:** a build gets the tag `env:<name>` for each environment that runs it. What a cluster shares counts for every environment on it
- **Active:** what is in use, the latest build of each container, the newest build of each version line, and what the newest [bundles](Bundle-SBOMs.md#what-follows-from-it) deliver
- **Inactive:** all other containers. They are not checked any more, and Dependency-Track deletes their entries after 30 days, with the decisions made there. The build itself is never deleted
- A container without an SBOM is shown as not checked where it runs, and never as safe

A build in use must not lose its checks because of a mistake. So **no build becomes inactive** when:

- an environment that Vardhall knows has no file
- a file is empty, incomplete, from the future, too old, or older than the last one. It can then add builds to an environment, and takes none away
- a container seems to be there under another name, or the latest build has no SBOM

An unreadable file stops the run before anything is changed. Only `--remove` removes an environment. Run one `vardhall mark` at a time.

## Version lines

- `vardhall upload --line 1.4` puts a build in a line. The newest build is the one with the highest version. The one uploaded last stays active too
- The tag `prune` in Dependency-Track, on the newest build of a line, ends the line. A build in use stays active anyway, and a later build opens the line again
- When an older build of an ended line is still there after the deletion, it becomes the newest. Give it the tag too

## How old the data is

The pages show the time of the last file of each environment, or of its cluster when that is older. **After 30 days without a new file they warn** ([by default](Limits.md)), because something else can run there now. A file that
does not count, or a run that could not change everything, leaves the time as it was. "Not known" means that no file counted yet.
