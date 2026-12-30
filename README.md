# Vardhall

[![License](https://img.shields.io/github/license/yextly/vardhall)](LICENSE)

Software security hub: collects SBOMs, tracks known vulnerabilities and end-of-life dates, and shows
which products and environments are affected.

> **Status:** early design. The `vardhall` command-line tool is usable. The [web pages](#run-the-web-pages) are a first version.

## Goals

- Complete [CycloneDX](https://cyclonedx.org) SBOMs for .NET, npm, Python and container builds
- One place to see which products and environments contain a vulnerable or unsupported component
- What could not be checked is shown as such, never as safe

## Approach

Existing tools first, our own code only where they fall short.

## Collect the SBOM of a .NET application

Download the collector for Windows or Linux (x64) from the [releases](https://github.com/yextly/vardhall/releases), with
`SHA256SUMS` to check it. Releases after 0.1.0 also have it for Linux and macOS on ARM64. On Linux:

```bash
sha256sum --check --ignore-missing SHA256SUMS
install vardhall-linux-x64 /usr/local/bin/vardhall
```

For releases after 0.1.0, the [GitHub CLI](https://cli.github.com) can also prove that the release workflow of this repository built a file. Sign in once with `gh auth login`:

```bash
gh attestation verify vardhall-linux-x64 --repo yextly/vardhall --signer-workflow yextly/vardhall/.github/workflows/release.yaml
```

The program for macOS is not notarized by Apple, so macOS can refuse to open it. Check the file as above, then
[allow it](https://support.apple.com/en-us/102445) with "Open Anyway" in the settings "Privacy & Security".

Run it on the output folder of `dotnet publish`. Single-file executables work too:

```bash
vardhall collect --dotnet ./publish --out app.cdx.json
```

- Packages come from `deps.json`, and the runtime from `deps.json` or `runtimeconfig.json`
- A library that the build did not restore as a package is listed with `vardhall:identified` set to `false`, its hash
  and its file version. It gets no package URL, because a file version is not a package version. On Linux and macOS, the
  file version of a native Windows library cannot be read and is left out
- A library that is a link to a missing file is listed the same way, without a hash and a file version
- Links to other directories are followed, except a link back to a directory that contains it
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
export SYFT_FILE_METADATA_SELECTION=none
syft my-image --output cyclonedx-json=image.cdx.json
vardhall complete --sbom image.cdx.json --out image.cdx.json
```

- `SYFT_FILE_METADATA_SELECTION=none` leaves out the list of every single file. The packages stay the same. Dependency-Track finds no
  vulnerabilities in single files, and stores figures for each one every day
- The original entry stays, because other vulnerability data uses it
- The added entry has the property `vardhall:alias-of` with the original package URL. It is not a second runtime

For a .NET library that belongs to no package, Syft makes a package URL from the product name in the file, such as `Contoso Tools for .NET` or its translation. No NuGet package can have a name with
spaces, so the command removes these URLs. A name with letters outside of ASCII is kept, because an old or a private package can have one. Dependency-Track 5.2.3 stores each of these letters with 18 or more
characters, and refuses the whole SBOM when one URL gets longer than 1024. So the command removes a NuGet URL that would. The components stay and count as **not identified**.

Ubuntu and Debian publish vulnerabilities for the source of a package, such as `glibc`, and Syft lists what is installed, such as `libc6` and `libc-bin`. So the command adds each source
package once. It has the property `vardhall:alias-of` for every installed package that was built from it.

**Nothing is found for them until Dependency-Track has the data of the distribution.** The recommended settings load `Ubuntu`, with all its releases. The first download is about 1 GB.
For Debian, add `Debian` to `ecosystems` of `vuln-data-source/osv` in [the settings](#configure-dependency-track).

Do not add a single release, such as `Ubuntu:24.04:LTS`. [OSV](https://osv.dev) has not updated those files since October 2024, and has none for newer releases. A missing file also
stops Dependency-Track 5.2.3 from loading the other data of OSV.

## List the Kubernetes APIs of a Helm chart

Kubernetes removes old API versions in new releases. A chart that still uses one can no longer be installed. This writes the APIs that a rendered chart uses to an SBOM:

```bash
helm template shop ./charts/shop > rendered.yaml
vardhall apis --manifests rendered.yaml --name shop --version 1.4.0 --out shop-chart.cdx.json
```

- Each API is a component, such as `policy/v1beta1 PodDisruptionBudget`, with the property `vardhall:kind` set to `api`
- **It sees only what was rendered.** Give `helm template` the values and the `--kube-version` that you install with. A chart can use another API for another version of Kubernetes
- Something that is not a Kubernetes object is an error, because a missing API would not be noticed
- It does not say which APIs are removed. [Vardhall shows that](docs/wiki/Web-UI.md#kubernetes) after you upload the file
- Vulnerabilities do not apply to an API, so the [recommended settings](#configure-dependency-track) do not report it as not checked. Run `vardhall configure` before the first upload of
  such an SBOM

## Complete the SBOM of a Kubernetes cluster

[Trivy](https://github.com/aquasecurity/trivy) lists the version of Kubernetes, and the container runtime and operating system of each node. It gives them names of its own, such as
`pkg:k8s/k8s.io%2Fkubelet`, so nothing is found for them. **An old Kubernetes would look free of vulnerabilities.** Add the published names:

```bash
trivy k8s cluster-1 --format cyclonedx --skip-images --disable-node-collector --output cluster.cdx.json
vardhall complete --sbom cluster.cdx.json --out cluster.cdx.json
vardhall upload --sbom cluster.cdx.json --name cluster-1 --version 1.33.4 --latest --hub https://vardhall.example.com
```

`cluster-1` after `trivy k8s` is a context of your kubeconfig. The two options make Trivy only read: it loads no images, and starts nothing on the nodes. The images need
[SBOMs of their own](#upload-an-sbom).

- Kubernetes and containerd get their name on GitHub and their CPE name, once for each version in the cluster. Nodes can be older than the rest
- What has no published name is listed as not translated, such as etcd, CRI-O, the images of Kubernetes and the operating system of each node. It gets `vardhall:identified` set to `false`, so the hub shows it as not checked, and never as safe
- It fails, and writes no file, when the version of Kubernetes cannot be translated. EKS, GKE and OpenShift fix problems without changing the version, so their clusters are not supported
- A hotfix of AKS counts as the version it is based on. So a problem that the hotfix solved can still be reported
- `vardhall upload` refuses the SBOM of a cluster that was not completed, or was completed by an older version that marked less. Then run `vardhall complete` again
- **Use the name from the [files of the environments](docs/wiki/Environment-SBOMs.md) as `--name`,** and the version of Kubernetes as `--version`, always with `--latest`. The next `vardhall mark` then
  records the cluster for its own environment and for each one that runs on it
- A cluster has one version at a time. After an update of Kubernetes, `vardhall mark` counts only the new one
- Upload it again when nodes change, such as every night. The same version replaces what was there

## Configure Dependency-Track

[Dependency-Track](https://dependencytrack.org) finds the vulnerabilities for Vardhall. This command is the only one that talks to it directly. The others send to Vardhall, so nothing
else has to know its address or a key of it.

**Do this before the first upload.** With its default settings, Dependency-Track asks public registries such as nuget.org about every package, and so sends them the
names of your internal ones.

```bash
export VARDHALL_DEPENDENCY_TRACK_KEY=...
vardhall configure --settings config/dependency-track.json --dependency-track https://dependency-track.example.com --dry-run
```

The recommended settings need Dependency-Track 5.1 or later, because they turn on the lists of exploited vulnerabilities of CISA and ENISA.

- [config/dependency-track.json](config/dependency-track.json) has the settings Vardhall recommends. Copy it, change it and keep it in version control
- Remove `--dry-run` to apply them. A second run changes only what is different, so it also brings back what somebody changed by hand
- **Run it again after every upgrade of Dependency-Track**, before the next upload, and best also every night. A new version can add a registry that is on, and it
  adds back one that was deleted
- A name that Dependency-Track does not know is an error, because it would be accepted there and do nothing
- `registries` lists the package registries that may be asked, such as `npm/npm-public-registry`. All others are switched off
- `properties`, `extensions` and `policies` change only what they name
- **Obsolete entries are deleted after 30 days** with the recommended settings. On a Dependency-Track that is already in use, look at its inactive entries first
- It does not look at notifications, at other programs connected to Dependency-Track, or at plugins the file does not name. They can send names too
- The file has no place for passwords. Dependency-Track keeps them as secrets, and its settings use their names
- The API key needs the permissions `SYSTEM_CONFIGURATION_READ`, `SYSTEM_CONFIGURATION_UPDATE`, `POLICY_MANAGEMENT_READ`, `POLICY_MANAGEMENT_CREATE` and
  `POLICY_MANAGEMENT_UPDATE`. Use another key than the one of the pipelines

## Upload an SBOM

Send the SBOM of each build to [the hub](#run-the-web-pages), which stores it in Dependency-Track 5. An administrator creates the key on the page "Keys":

```bash
export VARDHALL_HUB_KEY=...
vardhall upload --sbom image.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest --hub https://vardhall.example.com
```

- For a container, `--name` is the repository with its registry, and `--version` is the tag. `vardhall mark` finds the build only that way. The name is
  stored in lower case
- `--latest` says that this is the newest build of that name. Leave it out for a fix of an older version, or that one takes the place of the newest. It
  counts only the first time a version is uploaded, so repeating an old build is safe
- `--line 1.4` says which version line the build belongs to. The newest build of each line stays checked, even when nobody uses it yet, so a fix of an
  older version is not forgotten. It counts only the first time too, and adds the tag `line:1.4`
- A build that is not the newest stays active until `vardhall mark` finds that nobody uses it
- It waits until Dependency-Track has imported the SBOM, for about ten minutes at most. It ends with 0 only then, and with 1 in all other cases
- It tries again when Vardhall or Dependency-Track is not reachable for a moment, or when uploads at the same time disturb each other
- A failed upload can leave an empty entry, which looks safe and can count as the latest build. The message says so. Upload a valid SBOM under the same version
- An SBOM without components is refused, because it would look safe
- An SBOM can have 100 MB, and 30 MB when it is compressed for the way to the hub. A proxy in front of the hub can allow less
- The key has to be for "Uploading SBOMs". It opens nothing else

### Upload a bundle

A [bundle SBOM](docs/wiki/Bundle-SBOMs.md) says which applications each container ships. Upload it the same way, under the name and version of the bundle:

```bash
vardhall upload --sbom suite.cdx.json --name contoso-suite --version 7.0 --latest --hub https://vardhall.example.com
```

- Without it, Vardhall does not know where an application runs
- The order does not matter. An application without an SBOM is listed as not checked until its SBOM is uploaded
- Give the bundle a name that no application has

## Mark the builds in use

Dependency-Track does not know which builds run somewhere. Give Vardhall one [environment SBOM](docs/wiki/Environment-SBOMs.md) for each environment and
cluster, and it tags the containers in use, with the applications inside them, and stops the checks of those nobody uses:

```bash
export VARDHALL_HUB_KEY=...
vardhall mark --environments ./environments --hub https://vardhall.example.com --dry-run
```

- Read the containers listed as not checked first. One that is in the hub under another name looks unused there
- Remove `--dry-run` to apply the changes. Running it again is safe. Do not run it while SBOMs are uploaded
- The containers have to be in Dependency-Track 5 as `vardhall upload` stores them. Upload the newest build with `--latest`, and each build
  of a supported version with `--line`, or they become inactive until they are in use
- When a version is not supported any more, add the tag `prune` to its newest build in Dependency-Track. It becomes inactive when nobody uses it
- The key has to be for "Marking builds in use". It opens nothing else
- The hub answers when everything is done. The first run changes every build in use and can take minutes, so a proxy in front of the hub has to wait that long.
  When it does not, the hub still finishes, and its log says how many builds were changed. A second run at the same time is refused
- Applications are marked through the [bundles](docs/wiki/Bundle-SBOMs.md). One that no bundle lists stays as it is
- Unused applications and bundles stay active, because an application can also be installed without a bundle, where Vardhall does not see it. When that never
  happens, `--deactivate-applications` makes them inactive like the containers
- `--remove <name>` confirms that an environment does not exist any more. It is needed once
- Dependency-Track can remove an entry that stays inactive, permanently and with the decisions made about it. `vardhall configure` sets that to 30 days
- A file older than two days is not trusted. Change it with `--max-age-days`
- It ends with 0 when it is done, with 1 when something failed, and with 2 when it is done but needs attention. Containers and
  applications without an SBOM are listed, and do not change the result
- Known limit: the digest of a container is not compared yet

## Show what is inside

```bash
export VARDHALL_HUB_KEY=...
vardhall ls environments/contoso/test --hub https://vardhall.example.com
```

```text
environments/contoso/test
  clusters/cluster-1
    containers/registry.example.com/ingress/4.2.0
  bundles/contoso-suite/7.1
    containers/registry.example.com/web/shop/1.4.0
      applications/shop-cart/3.1.0
      applications/shop-reports/2.0.0  (no SBOM)
```

Everything has one path:

| Path | Names |
| --- | --- |
| `environments/<name>` | An environment |
| `clusters/<name>` | A cluster |
| `bundles/<name>/<version>` | A bundle |
| `containers/<registry and repository>/<tag>` | A container |
| `applications/<name>/<version>` | An application, or a chart |

- With a `/` at the end, the path is a folder: `environments/contoso/` lists all environments of Contoso, and `bundles/contoso-suite/` all versions of that bundle
- `--holders` shows the other direction: what leads to an item, up to the environments
- Upper and lower case are the same in a name, and different in a version
- A `/` in a version is written `%2F`, and `%` is always written `%25`. A `/` at the start or end of a name, or two in a row, are written `%2F` too, and control characters like `%1B`.
  The command prints paths as it accepts them
- A path never starts with `/`, because Git Bash on Windows would turn it into a folder of the computer
- `no SBOM` means that nothing about it was ever checked, and `inactive` that nobody looks for new vulnerabilities in it. `applications not known` means that a bundle lists applications for another
  version of the container, also from another registry, and none lists any for this one. `no version` means that Dependency-Track has an entry without one, so its path is a folder
- **A bundle is shown in an environment when it is active and all its containers run there,** also when some run only in its cluster, because an environment lists only containers. The containers
  of the others are shown without a bundle
- A cluster without [its SBOM](#complete-the-sbom-of-a-kubernetes-cluster) is listed as an environment, because nothing says what it is
- It reads the builds as they are now, so a page can be up to five minutes behind
- It ends with 0 when it shows something, and with 1 when it cannot, or nothing has this path
- The key has to be for "Reading"

## Find what a vulnerability affects

```bash
export VARDHALL_HUB_KEY=...
vardhall affected CVE-2026-1000 --hub https://vardhall.example.com
```

It lists the active builds that contain the vulnerability, and the environments where they are in use.

- The same problem often has a CVE and a GHSA number. Dependency-Track finds nothing under one when it stored the problem under the other. This command
  follows all the names Dependency-Track knows
- A container without an environment is not marked as in use. Run `vardhall mark` first
- An application is shown with the bundles that deliver it. When no bundle lists it, where it runs is not known
- Obsolete builds are listed apart. Dependency-Track does not check them any more, so there can be others
- Vulnerabilities that somebody decided to suppress are left out, as in Dependency-Track, and so is what it could not check
- Dependency-Track knows the other names only when its source sends them. With OSV this needs `aliasSyncEnabled`, which the recommended settings turn on. Records of
  JVN never have a CVE number, so search for both
- Every plugin that looks for vulnerabilities is asked. When one does not answer, the search fails, because a short list looks like a complete one.
  One that nobody allowed to give names to a service outside is named, but not asked
- It ends with 0 when the search is complete, with 1 when it failed, and with 2 when no plugin knows the number. That does not mean that nothing
  is affected
- The key has to be for "Reading"

## Run the web pages

They show which environments and bundles are affected, what is in use, and what could not be checked. [Web UI](docs/wiki/Web-UI.md) explains each page, and
[Sign-in](docs/wiki/Sign-in.md) who gets in. There is no download yet, so run them from the source, with the .NET 11 SDK and a PostgreSQL database for the accounts.

**Only for a look?** [Try it](docs/wiki/Try-it.md) starts everything on your own computer with Docker Compose, Dependency-Track and examples included.

The builds and the vulnerabilities come from [plugins](docs/wiki/Plugins.md). Start the one for Dependency-Track first. It is the only part that gets the key of Dependency-Track:

```bash
export VARDHALL_PLUGIN_KEY=...              # the same for both, such as from "openssl rand -hex 32"
export VARDHALL_DEPENDENCY_TRACK_KEY=...
dotnet run --project src/DependencyTrackPlugin -- --dependency-track https://dependency-track.example.com --urls http://127.0.0.1:5100
```

Then the pages, in another terminal:

```bash
export VARDHALL_PLUGIN_KEY=...
export VARDHALL_DATABASE='Host=localhost;Database=vardhall;Username=vardhall;Password=...'
dotnet run --project src/Hub -- setup --password-file "$HOME/vardhall-first-password"
dotnet run --project src/Hub -- --plugins http://127.0.0.1:5100
```

Then open `http://localhost:5000`, and sign in as `admin` with the password in the file. Leave the code empty this one time. The page then asks for a new password and an
authenticator app. Delete the file after that.

- **Run `setup` again after every update,** before the pages start. It brings the tables up to date, and never creates a second administrator
- **Use HTTPS for every address but `localhost`.** Browsers do not keep the session without it. The pages do not speak HTTPS themselves without a certificate, so put them
  behind something that does. `--AllowedHosts vardhall.example.com` limits the names they answer to
- **Name the network of that proxy,** with `--proxy-network 192.0.2.0/24`. Otherwise the [limits for signing in](docs/wiki/Sign-in.md#limits) take everybody for one client
- Nobody can sign in as administrator any more? `dotnet run --project src/Hub -- recover --account admin` prints a link that works for 15 minutes.
  The old password and the open sessions of the account end at once
- The audit log is kept for 90 days. `--audit-days 365` changes that
- The key of Dependency-Track stays in the plugin, and is never sent to the pages or the commands. [Plugins](docs/wiki/Plugins.md#the-plugin-for-dependency-track) lists the
  permissions it needs. Reading is enough when nobody uploads or marks
- If access to projects is limited in Dependency-Track, the key needs access to all of them. Otherwise builds are missing and nothing says so
- What was read is kept for 5 minutes, and the top of each page shows its time. The first page after that waits until the plugins are read again
- When a plugin stops, what it found last stays, and every page says from when that is. The page "Plugins" shows the state of each. The database keeps it, so that is also true after a restart
- The page "End of life" needs the [plugin for support dates](docs/wiki/Plugins.md#the-plugin-for-support-dates), or a file of [your own](docs/wiki/Plugins.md#your-own-support-dates) in `--support-dates`.
- The page "Kubernetes" needs the [plugin for Kubernetes](docs/wiki/Plugins.md#the-plugin-for-kubernetes). `--kubernetes-version 1.33` names the lowest release that you run, when not every cluster has an SBOM
- [False alarms](docs/wiki/False-alarms.md) are recognized only with the [plugin for fixed versions](docs/wiki/Plugins.md#the-plugin-for-fixed-versions). Each check can be turned off, or only count
- What could not be checked needs the policies of the [recommended settings](#configure-dependency-track). Run `vardhall mark` first, or nothing is shown as in use

For a look on your own computer without accounts, `--environment Development --sign-in none` needs no database. It has no keys, so nobody can upload or mark there. Any address that
other computers can reach then stops the start.

**For a test installation, `--test-mode true` asks nobody for an authenticator code.** The password is still needed. It also works in a container or on a server. Never use it for
[real data](docs/wiki/Sign-in.md#test-mode).

## Run the tests

The tests of the accounts need a PostgreSQL server where they can create databases. Without it, they are skipped:

```bash
docker run --detach --publish 5432:5432 --env POSTGRES_PASSWORD=test postgres:18
export VARDHALL_TEST_DATABASE='Host=localhost;Username=postgres;Password=test'
dotnet test
```

## Requirements

.NET does not have to be installed. On Linux, OpenSSL does. To build the collector yourself:

```bash
dotnet publish src/Collector --runtime linux-x64
```

## Layout

```
src/      source code
config/   recommended settings of the hub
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
