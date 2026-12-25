# Environment SBOMs

To answer "which environments are affected?", Vardhall has to know what each one runs. The organization supplies that as an SBOM. Vardhall never
reads the deployment configuration itself, whatever tool it is written for. The job that reads these files is not built yet.

Vardhall has no access to private registries or repositories. It works only with the data it is given, and cannot find out by itself what is missing from
it. Whatever needs that access, such as reading the digest of a container, is done by the organization before it supplies the file.

## The file

- One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each environment, and one for each cluster
- What all environments of a cluster share, such as the ingress, goes in the file of the cluster
- It lists the containers only. What is inside each container comes from the SBOM of that container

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

- The files decide which builds are in use, and so which ones are checked for new vulnerabilities
- A missing, unreadable or old file changes nothing and is reported. A build in use must never stop being checked because of an error
- An environment that disappears is removed only after a person confirms it
- A container without an SBOM is shown as a gap, never as safe
