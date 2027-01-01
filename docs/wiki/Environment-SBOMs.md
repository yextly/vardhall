# Environment SBOMs

An environment SBOM says which containers run in an environment. You supply it, from your deployment configuration or your cluster. Vardhall never connects to either.

**For Kubernetes and Docker, you do not need this file:** [`vardhall link --running`](Commands.md#what-kubernetes-or-docker-runs) reads their own lists. Use the file when the list comes from somewhere else, or when it should say what could not be read.

## The file

One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each environment, one for each cluster, and one for each VM that runs containers itself. What all environments of a cluster share, such as the ingress, goes in the file of the cluster.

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
| `environment`, `cluster` or `vm` | Property `vardhall:environment:kind` | Yes |
| The cluster it runs on | Property `vardhall:environment:cluster` | For an environment on a cluster |
| Each container | `components`, with type `container`, the repository with its registry as `name`, and the tag as `version` | Yes |
| Digest of each container | `purl` of type `oci` | Recommended |
| What could not be read | One property `vardhall:gap` for each problem | When there is one |
| Whether the list is complete | `compositions`, as `complete` or `incomplete` | Yes |

It lists containers only. The VMs of an environment are not in it, so [link](Commands.md#link) them by their paths. The applications of the containers come from [the uploads of the containers](Commands.md#which-applications-are-inside-a-container) or from the [bundle SBOMs](Bundle-SBOMs.md).

## What `vardhall link` does with it

[`vardhall link --from`](Commands.md#link) reads one file, for one environment, cluster or VM. The name and the kind in the file have to be the same as in the path. When you have the bundles, linking them needs no file.

- **In use:** each container is in use there, with [the applications inside](Commands.md#which-applications-are-inside-a-container). What a cluster shares counts for every environment on it, and what a VM runs for each environment that has the VM
- **Not there any more:** the containers that a complete file does not list. An incomplete file takes nothing away
- A container or VM without an SBOM is shown as not checked where it runs, and never as safe
- A file that is empty, from the future, or older than the last one is refused, and nothing changes
- What somebody reported after a file was made stays, although the file does not list it. The command says so
- When nobody reported what the cluster runs, `vardhall link` says so, and the age of the data is "Not known"

## What stays checked

Vardhall keeps a build active in Dependency-Track when it is in use, when it is the latest one or the newest of its version line, and when one of these [bundles](Bundle-SBOMs.md#what-follows-from-it) delivers it. A bundle stays active too while one of its containers is in use. So does what somebody uploaded or renewed [lately](Expiry.md). A VM has only one SBOM, which stays active while the VM is in an environment or cluster, while something runs on it, or while its last upload counts. An inactive one that is needed becomes active again.

**A build becomes inactive only** when somebody [retires](Commands.md#retire) it, or when its time is over and the [expiry](Expiry.md) is on. Dependency-Track deletes the entry 30 days later, with the decisions made there. The build itself is never deleted.

- `vardhall upload --line 1.4` puts a build in a version line. The newest build is the one with the highest version. The one uploaded last counts too
- A retired build counts neither as the latest nor as the newest. In Dependency-Track it has the tag `prune`. Vardhall writes this tag, and does not read it

## How old the data is

The pages show the oldest report of something that runs in an environment, on its VMs, or that its cluster shares. A file counts from its `timestamp`, and an incomplete one does not make the data newer. Repeat `vardhall link` with everything that runs there, for example each week. **Without a new report, it is [over](Expiry.md) after 30 days** by default, and the pages say that something else can run there now.

## After an update from `vardhall mark`

Earlier versions had the command `vardhall mark`, with a folder of files for all environments. The hub takes over what it found, by itself and once. After that, it does not read the tags `env:` any more. It only writes them, so that you can go back to the version before.

- Replace `mark` with one `link` for each environment and cluster. The key stays the same
- `--remove` is now `unlink`, and `--deactivate-applications` and `--max-age-days` are gone
- What was taken over stays until a complete file replaces it or `unlink` takes it away. So when you link a bundle now, take the old containers and applications away once: `vardhall ls environments/contoso/test` shows them
- A container that the cluster shares is taken over for the cluster only. When an environment runs one of its own too, report it again
- "Not known" as the age means that the earlier version did not know it either, or that nobody reported the cluster
- When you go back to the version before and update again later, what `mark` found in between is not taken over. Report each environment and cluster again
