# Collecting SBOMs

Vardhall can only find problems in components that an SBOM names. Each build makes its SBOM and [uploads](Commands.md#upload) it.

| Build | Use | Names added by |
| --- | --- | --- |
| Container | [Syft](https://github.com/anchore/syft) | [`vardhall enrich`](Commands.md#a-container) |
| VM or physical server | Syft, [without the disks of its containers](Commands.md#a-vm) | [`vardhall enrich`](Commands.md#a-vm) |
| .NET application | [`vardhall collect`](Commands.md#collect) | |
| Python application | [CycloneDX Python](https://github.com/CycloneDX/cyclonedx-python), see [below](#python) | |
| npm application | Any tool that writes CycloneDX and passes the [check](#is-it-complete) below | |
| Kubernetes cluster | [Trivy](https://github.com/aquasecurity/trivy) | [`vardhall enrich`](Commands.md#a-kubernetes-cluster) |
| Helm chart | [`vardhall apis`](Commands.md#apis) | |

**Look first whether Dependency-Track [compares the kind of package](Hub.md#which-packages-are-compared).** With the recommended settings, it does so for NuGet, npm, Java, Python, Go, Ubuntu, Debian and Alpine. For all others, such as Rust or Red Hat, little or nothing is found, and the pages show them as "Not checked".

`vardhall upload` adds these names too, so the extra step is only needed to see or keep the result.

Make the SBOM after the build, from what is delivered. A server changes without a build, so describe it again and again, such as every night. Use fixed versions of the tools, and compare the result before you move to a new one.

## Is it complete?

Compare the SBOM of a real product with what the build recorded, such as `deps.json`, `package-lock.json` or the list of pip. It should have:

- **Everything that is delivered,** also packages that other packages brought in
- **The exact name and version of each package,** as a package URL. The version of a file is not the version of its package
- **Files that nobody can identify,** listed as unidentified and not left out
- **The .NET runtime,** included or shared
- **No build tools,** or marked ones. Mark development packages of npm and do not drop them, because web applications often deliver code from them

The SBOM of a container lists packages. A file that belongs to no package is not visible in it.

## Python

A requirements file is not enough: it often names only the direct packages. Install the requirements in a new environment, without the development packages, and let the tool list what is there. The
[tests](../../tests/collectors/README.md#python) have the commands.

**The SBOM is exact only when the target installs the same.** When the packages are installed on the target, the file has to have the version of every package, indirect ones included, for the same system and the same Python. With
`pip install --require-hashes`, they are also the same files. Otherwise, make the SBOM on the target.
