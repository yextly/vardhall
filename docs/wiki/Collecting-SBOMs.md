# Collecting SBOMs

The hub can only find problems in components it knows about, so the collectors come before the hub.

## Decisions

- **Each build creates its SBOMs** and uploads them to the hub.
- **Existing tools first.** Where a tool works as expected, the pipeline runs it directly, with nothing of ours around it.
- **Our own collector only where they fail.** It is a command-line tool for several operating systems. It becomes a
  container only if that proves necessary.
- **The choice is made for each type:** .NET, npm, Python and containers. One weak result does not mean writing
  everything ourselves.
- **SBOMs are collected after the build.** Files that were good enough to build with are good enough to collect from.
- **[Syft](https://github.com/anchore/syft) reads containers,** the images of operating systems and build runners included. Our collector then adds the
  nuget.org name of a .NET runtime built by a Linux distribution, because vulnerabilities are published under that name.
  It also adds the source packages of Ubuntu and Debian, for the same reason.
- **Syft lists packages, not single files.** By default it lists every file of the system too. That is most of the SBOM, and nothing is found in
  it. So files that belong to no package are not visible in the SBOM of a container.
- **The format is [CycloneDX](https://cyclonedx.org).**
- **Tool versions are fixed.** The tests are repeated before moving to a new version.
- **Kubernetes, Ubuntu and Azure are described with SBOMs too,** so the hub has one kind of input.
- **A Kubernetes API is a component too,** because a new release of Kubernetes can remove it. Our collector lists the APIs of a rendered Helm chart. Their versions are names and not
  numbers, so they are only compared for being the same.

## What a complete SBOM contains

A tool works as expected when its SBOM of a real product has:

- **Everything that is delivered,** including packages brought in by other packages
- **The exact package name and version,** as a package URL. The version of a file is not the version of its package
- **Files nobody can identify,** listed as unidentified instead of left out
- **Build tools, left out or marked,** so they do not count as delivered. Development packages of npm are always marked
  and never dropped, because web applications often deliver code from them
- **The .NET runtime,** both when the application includes it and when it is shared

The result is compared with what the build itself recorded: `deps.json`, `runtimeconfig.json` and `package-lock.json`.
