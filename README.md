# Vardhall

[![License](https://img.shields.io/github/license/yextly/vardhall)](LICENSE)

Vardhall shows which of your products and environments contain a vulnerable or unsupported component. It collects an SBOM of each build (a software bill of materials: the list of everything inside), has it checked, and shows the result on web pages.

> **Status:** a first version. The command-line tool can be downloaded. For the web pages, releases after 0.2.0 have a [Helm chart](docs/wiki/Kubernetes.md) and a [Compose project for one server](docs/wiki/One-server.md). Both are a preview.

- **Vulnerabilities**, with those that attackers use first
- **End of life:** products that get no more security fixes, and Kubernetes APIs that are retired
- **Where it runs:** which environments, clusters, servers and bundles (what you deliver together) are affected
- **What could not be checked** is listed apart, and not counted as safe. This needs [sources for the kinds of packages](docs/wiki/Hub.md#which-packages-are-compared) that you use

## Try it

With Docker, in the folder `compose`:

```bash
docker compose run --rm --build prepare
docker compose up -d --build
```

[Try it](docs/wiki/Try-it.md) has the first sign-in and invented examples.

## How it works

1. Each build makes a [CycloneDX](https://cyclonedx.org) SBOM and uploads it to Vardhall
2. Vardhall stores it in [Dependency-Track](https://dependencytrack.org), which finds the vulnerabilities. Other [plugins](docs/wiki/Plugins.md) know the support dates and the fixed versions
3. You tell Vardhall what each environment runs. It never connects to a cluster or a registry itself
4. The pages show what is affected, and people decide what to do about it

## Use the command-line tool

Download `vardhall` for Windows or Linux (x64), and `SHA256SUMS`, from the [releases](https://github.com/yextly/vardhall/releases). Releases after 0.1.0 also have it for Linux on ARM64. On Linux:

```bash
sha256sum --check --ignore-missing SHA256SUMS
install vardhall-linux-x64 /usr/local/bin/vardhall
```

.NET does not have to be installed. On Linux, OpenSSL does. The release can be older than this page. [Install](docs/wiki/Install.md#the-command-line-tool) says how to verify where a file was built.

| Command | Does |
| --- | --- |
| [`vardhall collect`](docs/wiki/Commands.md#collect) | Makes the SBOM of a published .NET application |
| [`vardhall complete`](docs/wiki/Commands.md#complete) | Adds the missing names to the SBOM of a container, a server or a cluster |
| [`vardhall apis`](docs/wiki/Commands.md#apis) | Lists the Kubernetes APIs that a Helm chart uses |
| [`vardhall upload`](docs/wiki/Commands.md#upload) | Sends an SBOM to Vardhall |
| [`vardhall link` and `unlink`](docs/wiki/Commands.md#link) | Tell Vardhall what an environment, a cluster or a VM runs |
| [`vardhall renew`](docs/wiki/Commands.md#renew) | Says that builds, or what an environment runs, still count |
| [`vardhall retire`](docs/wiki/Commands.md#retire) | Ends builds, a version line, an environment, a cluster or a VM at once |
| [`vardhall ls`](docs/wiki/Commands.md#ls) | Shows what is inside an environment, a cluster, a VM, a bundle or a container |
| [`vardhall affected`](docs/wiki/Commands.md#affected) | Shows where a vulnerability is |
| [`vardhall configure`](docs/wiki/Commands.md#configure) | Applies safe settings to Dependency-Track. **Run it before the first upload** |

For example, for a container. The hub is the server of Vardhall, and an administrator makes the key on its page "Keys", for "Uploading SBOMs":

```bash
export VARDHALL_HUB_KEY=...
SYFT_FILE_METADATA_SELECTION=none syft registry.example.com/web/shop:1.4.0 --output cyclonedx-json=shop.cdx.json
vardhall complete --sbom shop.cdx.json --out shop.cdx.json
vardhall upload --sbom shop.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest --hub https://vardhall.example.com
```

## Documentation

| To | Read |
| --- | --- |
| Run Vardhall for real | [Install](docs/wiki/Install.md) |
| Look up a command | [Commands](docs/wiki/Commands.md) |
| Make good SBOMs | [Collecting SBOMs](docs/wiki/Collecting-SBOMs.md) |
| Understand the pages | [Web UI](docs/wiki/Web-UI.md) |
| See everything | [Wiki](docs/wiki/Home.md) |

## Build and test

It needs the .NET 11 SDK. Without the database, the tests of the accounts are skipped:

```bash
docker run --detach --publish 5432:5432 --env POSTGRES_PASSWORD=test postgres:18
export VARDHALL_TEST_DATABASE='Host=localhost;Username=postgres;Password=test'
dotnet test
dotnet publish src/Collector --runtime linux-x64
```

[CONTRIBUTING.md](CONTRIBUTING.md) says how to contribute, and [SECURITY.md](SECURITY.md) how to report a vulnerability.

## License

[MIT](LICENSE)
