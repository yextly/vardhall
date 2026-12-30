# Bundle SBOMs

A bundle SBOM lists the containers that are delivered together, and the applications inside each of them. A container can also say by itself [which applications are inside](Commands.md#which-applications-are-inside-a-container). That counts before the bundle, and the bundle then only says what is delivered together.

| Level | What it is | Its SBOM comes from |
| --- | --- | --- |
| Bundle | What is delivered together | The build that puts the bundle together |
| Container | An image with its tag | [Syft](Commands.md#a-container) |
| Application | One deployable part of a product, inside one or more containers | [`vardhall collect`](Commands.md#collect), or another tool |

## The file

One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each version of the bundle:

```json
{
  "bomFormat": "CycloneDX",
  "specVersion": "1.6",
  "serialNumber": "urn:uuid:6f0c1f0e-52a3-4f0b-9d3e-0c5b8c1d7a42",
  "version": 1,
  "metadata": {
    "timestamp": "2026-01-31T22:00:00Z",
    "component": { "type": "platform", "bom-ref": "bundle", "name": "contoso-suite", "version": "7.0" },
    "properties": [{ "name": "vardhall:bundle", "value": "true" }]
  },
  "components": [
    { "type": "container", "bom-ref": "shop", "name": "registry.example.com/web/shop", "version": "1.4.0" },
    { "type": "application", "bom-ref": "cart", "name": "shop-cart", "version": "3.1.0" },
    { "type": "application", "bom-ref": "reports", "name": "shop-reports", "version": "2.0.0" }
  ],
  "dependencies": [
    { "ref": "bundle", "dependsOn": ["shop"] },
    { "ref": "shop", "dependsOn": ["cart", "reports"] }
  ]
}
```

| Content | Field | Required |
| --- | --- | --- |
| Name and version | `metadata.component`, with type `platform` | Yes |
| That it is a bundle | Property `vardhall:bundle` with the value `true` | Yes |
| Each container | `components`, with type `container`, the repository with its registry as `name`, and the tag as `version` | Yes |
| Digest of each container | `purl` of type `oci` | Recommended |
| Each application | `components`, with type `application`, and the `name` and `version` of its upload | Yes |
| Which applications a container ships | `dependencies`, from the container to its applications | Yes, unless its own upload says it |

- **Do not put the applications inside the `components` of their container.** Dependency-Track loses such links, so `vardhall upload` refuses the file
- An application in two containers is listed once, and both depend on it. One without a container is refused
- Write the containers exactly as in the [environment SBOMs](Environment-SBOMs.md)
- Give the bundle a name that no application or container has

[Upload](Commands.md#upload) it like every other SBOM. The order does not matter.

## What follows from it

- An application is in use where a container that ships it is in use, also when that container has no SBOM
- An application without an SBOM is shown as not checked, and never as safe
- What the latest bundle, and the newest of each version line, deliver stays checked, also when nobody uses it yet
- An application that no container and no bundle names is never changed. One that only a bundle names, while the container says something else, loses the tag `env:` and stays active. When a new list of the same container or bundle leaves one out, it keeps the tag `env:` that it had, until somebody removes it in Dependency-Track
- When the applications of a container seem to be missing, `vardhall mark` names the container, and no application or bundle becomes inactive. It notices this only when they are known for another version of the container,
  or for one with a similar name
