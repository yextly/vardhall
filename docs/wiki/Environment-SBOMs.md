# Environment SBOMs

To answer "which environments are affected?", Vardhall has to know what each one runs. The organization supplies that as an SBOM. Vardhall never
reads the deployment configuration itself, whatever tool it is written for.

Vardhall has no access to private registries or repositories. It works only with the data it is given, and cannot find out by itself what is missing from
it. Whatever needs that access, such as reading the digest of a container, is done by the organization before it supplies the file.

## The file

- One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each environment, and one for each cluster
- What all environments of a cluster share, such as the ingress, goes in the file of the cluster
- It lists the containers only. What is inside each container comes from the SBOM of that container, and its applications from the [bundle SBOMs](Bundle-SBOMs.md)

| Content | Field | Required |
| --- | --- | --- |
| Name, unique and stable | `metadata.component`, with type `platform` | Yes |
| When the list was made | `metadata.timestamp` | Yes |
| `environment` or `cluster` | Property `vardhall:environment:kind` in `metadata.properties` | Yes |
| Name of the cluster it runs on | Property `vardhall:environment:cluster` in `metadata.properties` | For an environment on a cluster |
| Each container | `components`, with type `container`, the repository with its registry as `name`, and the tag as `version` | Yes |
| Digest of each container | `purl` of type `oci` | Recommended |
| What could not be read | One property `vardhall:gap` in `metadata.properties` for each problem | When there is one |
| Whether the list is complete | `compositions`, as `complete` or `incomplete` | Yes |

Without the digest, a container is found by its repository and tag. That is wrong when a tag is pushed again with other content.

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

## How it is used

`vardhall mark` reads the files and marks the container builds in Dependency-Track. The [README](../../README.md) shows how to run it.

The pages show for each environment the time that its last file has, or the one of its cluster when that is older. **After 30 days without a new file they warn** ([by default](Limits.md)), because something else can run there now, for example when the nightly run stopped. A file that is too old, from the future, empty or incomplete does not count as
a new one, and neither does a run that could not change everything. Vardhall does not know the time of files from before it kept this, so it says "Not known" until a file counts.

The time stays as it was, or "Not known", also in these cases, because a part of what the page shows is then older:

- The file of the cluster is missing or does not count
- None of the containers in the file has an SBOM in the hub, and older builds are still marked
- The builds on the page were read before the last run, for example because Dependency-Track does not answer

The time says nothing about an application whose container is in no bundle. It stays in use as before, and `vardhall mark` names the container.

**A file that is older than the last one is not trusted,** for example when somebody runs yesterday's job again. It can add builds in use, and it takes none away. The same file again is fine. Run only one `vardhall mark` at a time, because two with different files can mix their marks.

- Each build gets the tag `env:<name>` for every environment that uses it. What a cluster shares gets the tag of each environment on that cluster too, and so does the
  SBOM of the cluster itself when it was uploaded under the same name
- A container without an SBOM in the hub has no build that could get a tag. Vardhall remembers it by itself, and the pages show it as not checked where it runs, also when an
  environment runs nothing else. It leaves the list when its SBOM is uploaded. Until the next `vardhall mark`, its build does not count as in use. That run
  marks it also without a file of the environment, or with an incomplete one
- A build in use is active. So are the latest build of each container and the newest build of each version line, even when nobody uses them yet. The others become inactive, which means obsolete: they are not checked for new vulnerabilities any more
- The version line comes from the tag `line:<name>`, which `vardhall upload --line` adds. The newest build is the one with the highest version. The one uploaded last
  stays active too, because a version may be no number
- A person closes a line with the tag `prune` on its newest build. The build before does not take its place, and a later build opens the line again. The tag works on
  the latest build too. A build in use stays active even with the tag
- Dependency-Track is set to remove an entry 30 days after it became inactive, together with the decisions made about it. The build itself is never deleted.
  An environment that goes back to such a build shows it as not checked, until its SBOM is uploaded again
- After that, an older build of a closed line that is still in the hub becomes its newest. Mark that one too
- Applications follow their containers, as the [bundle SBOMs](Bundle-SBOMs.md) say. Applications that no bundle lists, and other tags, stay as they are

A build in use must never stop being checked because of an error. So:

- An unreadable file stops the run before anything is changed
- An environment without a file keeps its builds and is reported, also when Vardhall only remembers a container without an SBOM there
- An old, empty or incomplete file can add builds to an environment, but takes none away
- A container that seems to be in the hub under another name is reported
- A latest build without an SBOM, which a failed upload leaves behind, is reported
- With any of these problems, no build becomes inactive
- An environment is removed only when a person asks for it, with `--remove`
- A container without an SBOM in the hub is reported as not checked, never as safe

An environment that was never supplied, or that never had a container in the hub, cannot be noticed when it is missing. The organization has to supply all
of them.
