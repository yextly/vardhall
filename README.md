# Vardhall

[![License](https://img.shields.io/github/license/yextly/vardhall)](LICENSE)

Software security hub: collects SBOMs, tracks known vulnerabilities and end-of-life dates, and shows
which products and environments are affected.

> **Status:** early design. Only the .NET collector is usable.

## Goals

- Complete [CycloneDX](https://cyclonedx.org) SBOMs for .NET, npm, Python and container builds
- One place to see which products and environments contain a vulnerable or unsupported component
- What could not be checked is shown as such, never as safe

## Approach

Existing tools first, our own code only where they fall short.

## Collect the SBOM of a .NET application

Download the collector for Windows or Linux (x64) from the [releases](https://github.com/yextly/vardhall/releases), with
`SHA256SUMS` to check it. On Linux:

```bash
sha256sum --check --ignore-missing SHA256SUMS
install vardhall-linux-x64 /usr/local/bin/vardhall
```

Run it on the output folder of `dotnet publish`. Single-file executables work too:

```bash
vardhall collect --dotnet ./publish --out app.cdx.json
```

- Packages come from `deps.json`, and the runtime from `deps.json` or `runtimeconfig.json`
- A library that the build did not restore as a package is listed with `vardhall:identified` set to `false`, its hash
  and its file version. It gets no package URL, because a file version is not a package version. On Linux and macOS, the
  file version of a native Windows library cannot be read and is left out
- A library that is a link to a missing file is listed the same way, without a hash and a file version
- A file inside a single-file executable has the path `<executable>!/<file>`
- A shared runtime is listed with the lowest version the application accepts. The installed one is in the SBOM of the
  container or server
- It fails, and writes no file, when the folder has no .NET application
- Known limit: files are matched with `deps.json` by path. A library replaced under the same name, or removed after the
  publish, is still listed as the original package

## Complete the SBOM of a container

[Syft](https://github.com/anchore/syft) lists what a container or server contains. A .NET runtime from the packages of a
Linux distribution gets a name that does not exist on nuget.org, such as
`Microsoft.NETCore.App.Runtime.ubuntu.26.04-x64`, so the vulnerabilities published for the NuGet package are not found.
Add that name:

```bash
syft my-image --output cyclonedx-json=image.cdx.json
vardhall complete --sbom image.cdx.json --out image.cdx.json
```

- The original entry stays, because other vulnerability data uses it
- The added entry has the property `vardhall:alias-of` with the original package URL. It is not a second runtime
- Known limit: other packages of the distribution are not completed

## Requirements

.NET does not have to be installed. On Linux, OpenSSL does. To build the collector yourself:

```bash
dotnet publish src/Collector --runtime linux-x64
```

## Layout

```
src/      source code
tests/    tests and synthetic samples
docs/     documentation
scripts/  build and release scripts
```

## Documentation

The design and its decisions are in the [wiki](docs/wiki/Home.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Report vulnerabilities as described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)
