# Bundle SBOMs

Applications and containers are often built by different pipelines, so the SBOM of an application does not say which container ships it. A bundle SBOM closes that gap:
it lists what is delivered together, and which applications are inside each container.

As with the [environment SBOMs](Environment-SBOMs.md), the organization supplies the file. Vardhall does not look into a container to find out.

## The levels

| Level | What it is | Its SBOM comes from |
| --- | --- | --- |
| Bundle | What is delivered together | The build that puts the bundle together |
| Container | An image with its tag | [Syft](Collecting-SBOMs.md) |
| Application | One deployable part of a product, shipped inside one or more containers | `vardhall collect`, or another collector |
| Package | A library of NuGet, npm and so on | Listed in the SBOMs above |

## The file

One [CycloneDX](https://cyclonedx.org) 1.6 file in JSON for each version of the bundle.

| Content | Field | Required |
| --- | --- | --- |
| Type | `metadata.component`, with type `platform` | Yes |
| That it is a bundle | Property `vardhall:bundle` with the value `true` in `metadata.properties` | Yes |
| Each container | `components`, with type `container`, the repository with its registry as `name`, and the tag as `version` | Yes |
| Digest of each container | `purl` of type `oci` | Recommended |
| Each application | `components`, with type `application`, and the `name` and `version` under which its SBOM is uploaded | Yes |
| Which applications a container ships | `dependencies`, from the container to its applications | Yes |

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

- **Do not put the applications inside the `components` of their container.** Dependency-Track stores one flat list and drops where they belong, without an error.
  `vardhall upload` refuses such a file
- An application in two containers is listed once, and both containers depend on it
- An application without a container is refused, because nobody could say where it runs
- A container without applications is accepted, and the upload names it. When a bundle lists applications for another version of it, `vardhall mark` treats the link as forgotten
- The name and tag of a container have to be written as in the environment SBOMs, and nothing can be listed twice
- The bundle needs a name that no application or container has, because Dependency-Track has one entry for each name and version

## How it is used

1. `vardhall upload` sends the SBOM of each container and application, and the bundle SBOM. The order does not matter
2. `vardhall mark` follows the environments to their containers, and the bundles from there to the applications. Both get the tag `env:<name>`
3. `vardhall affected` shows the environments of an application, and the bundles that deliver it

These rules apply in addition to those of the [environment SBOMs](Environment-SBOMs.md#how-it-is-used):

- An application is in use where a container that ships it is in use, also when that container has no SBOM
- A bundle in use stays active. It gets no environment tag, because two bundles can deliver the same container
- What the latest bundle and the newest bundle of each version line deliver stays active, even when nobody uses it yet
- **Unused applications and bundles stay active.** An application can also be installed without a bundle, and Vardhall does not see that. It only loses its environment tags
- With `vardhall mark --deactivate-applications`, an application that a bundle lists becomes inactive when no active container ships it, and so does a bundle without an
  active container. Use it only when no application is installed without a bundle. Inactive entries are deleted after 30 days with the recommended settings
- An application that no bundle lists is never changed, because where it runs is not known
- An application without an SBOM is listed as not checked, never as safe. That ends when its SBOM is uploaded
- When the bundle of a container in use, or of the newest one, is missing, its applications are not known. The container is listed, and no application and no bundle
  becomes inactive in that run. The same holds while an entry without an SBOM is in the hub, which a failed upload leaves behind. With `--deactivate-applications`, the
  command then ends with 2. A missing bundle is noticed only when the bundles list applications for another version of the container, or for one with a similar name
