# Commands

`vardhall <command> --help` lists all options.

- The commands that talk to Vardhall need `--hub` and a [key](Sign-in.md#keys) in `VARDHALL_HUB_KEY`. Each says below which key
- They end with 0 when all went well, and with 1 when they failed. `mark` and `affected` can also end with 2

## collect

Makes the SBOM of a .NET application from the output of `dotnet publish`. Single-file executables work too:

```bash
vardhall collect --dotnet ./publish --out app.cdx.json
```

- A library that is no known package is listed as **not identified**, and never left out
- A shared runtime is listed with the lowest version that the application accepts. The installed one is in the SBOM of the container
- **Limit:** files are compared with `deps.json` by their path. A library that was replaced or removed after the publish is still listed as the original package

## complete

Some tools use names under which nobody publishes vulnerabilities. Then nothing is found, and the build looks safe. This command adds the published names.

### A container

```bash
export SYFT_FILE_METADATA_SELECTION=none
syft my-image --output cyclonedx-json=image.cdx.json
vardhall complete --sbom image.cdx.json --out image.cdx.json
```

- It adds the nuget.org name of a .NET runtime that a Linux distribution built, and the source packages of Ubuntu and Debian. The original entries stay
- It removes NuGet names that cannot exist, which Syft guesses from the product name of a file. These libraries count as not identified
- `SYFT_FILE_METADATA_SELECTION=none` leaves out the list of every single file. Nothing is found in it, and it takes a lot of storage
- The [recommended settings](#configure) load the vulnerabilities of Ubuntu, which is about 1 GB the first time. For Debian, add `Debian` to `ecosystems` there. Do not name a single release, such as
  `Ubuntu:24.04:LTS`: those files are old or missing, and a missing one stops Dependency-Track 5.2.3 from loading the rest

### A Kubernetes cluster

```bash
trivy k8s cluster-1 --format cyclonedx --skip-images --disable-node-collector --output cluster.cdx.json
vardhall complete --sbom cluster.cdx.json --out cluster.cdx.json
vardhall upload --sbom cluster.cdx.json --name cluster-1 --version 1.33.4 --latest --hub https://vardhall.example.com
```

`cluster-1` after `trivy k8s` is a context of your kubeconfig. With these two options, [Trivy](https://github.com/aquasecurity/trivy) only reads. The images need SBOMs of their own.

- **Use the name of the cluster in the [environment SBOMs](Environment-SBOMs.md) as `--name`,** the version of Kubernetes as `--version`, and always `--latest`. The next `vardhall mark` then connects it with
  its environments
- Upload it again when nodes change, such as every night. After an update of Kubernetes, only the new version counts
- What has no published name, such as etcd or the operating system of a node, is shown as not checked
- **EKS, GKE and OpenShift are not supported,** because they fix problems without changing the version. On AKS, a problem that a hotfix solved can still be reported

## apis

Kubernetes removes old APIs, and a chart that still uses one can no longer be installed. This lists the APIs of a rendered chart:

```bash
helm template shop ./charts/shop > rendered.yaml
vardhall apis --manifests rendered.yaml --name shop --version 1.4.0 --out shop-chart.cdx.json
```

- Upload the file like any other SBOM. The page [Kubernetes](Web-UI.md#kubernetes) then says which APIs go away
- **It sees only what was rendered.** Give `helm template` the values and the `--kube-version` that you install with

## configure

Applies the [recommended settings](Hub.md#settings-of-dependency-track) to Dependency-Track, 5.1 or later. It is the only command that talks to Dependency-Track itself.

**Run it before the first upload.** With its default settings, Dependency-Track asks public registries such as nuget.org about every package, and so sends them the names of your internal ones.

```bash
export VARDHALL_DEPENDENCY_TRACK_KEY=...
vardhall configure --settings config/dependency-track.json --dependency-track https://dependency-track.example.com --dry-run
```

- Remove `--dry-run` to apply them. A second run changes only what is different
- **Run it again after every upgrade of Dependency-Track,** before the next upload. A new version can add a registry that is on
- **Obsolete entries are deleted after 30 days** with these settings. On a Dependency-Track that is in use, look at its inactive entries first
- Copy [the file](../../config/dependency-track.json) and change it. `registries` lists the package registries that may be asked, and all others are switched off. The rest changes only what it names
- It does not look at notifications or other programs that are connected to Dependency-Track. They can send names too
- The key needs `SYSTEM_CONFIGURATION_READ`, `SYSTEM_CONFIGURATION_UPDATE`, `POLICY_MANAGEMENT_READ`, `POLICY_MANAGEMENT_CREATE` and `POLICY_MANAGEMENT_UPDATE`. Use it for nothing else

## upload

Sends the SBOM of a build. The key is for "Uploading SBOMs":

```bash
vardhall upload --sbom image.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest --hub https://vardhall.example.com
```

| Option | Use |
| --- | --- |
| `--name`, `--version` | For a container, the repository **with its registry**, and the tag. Otherwise `vardhall mark` does not find it |
| `--latest` | This is the newest build of that name. Leave it out for a fix of an older version. It counts only the first time a version is uploaded |
| `--line 1.4` | The version line of the build. The newest build of each line stays checked, also when nobody uses it yet. It counts only the first time too |
| `--contains applications/shop-cart/3.1.0` | Only for a container: an application inside, by the [path](#ls) of its name and version. Repeat it for each one |

- It ends with 0 only when Dependency-Track has imported the SBOM, which it waits for, about ten minutes at most
- **A failed upload can leave an empty entry, which looks safe.** The message says so. Upload a valid SBOM under the same version
- An SBOM without components is refused
- The limit is 100 MB, and 30 MB when it is compressed for the way to Vardhall. A proxy in between can allow less

### Which applications are inside a container

Vardhall cannot look into a container, so somebody has to say it. **Without that, it does not know where an application runs.** The build of the container knows it best:

```bash
vardhall upload --sbom image.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest \
  --contains applications/shop-cart/3.1.0 --contains applications/shop-reports/2.0.0 --hub https://vardhall.example.com
```

- Each application is uploaded by its own build, with an SBOM of its own. Until then it is shown as not checked. The order does not matter
- **Give all of them each time.** The last list replaces the one before. An upload without `--contains` changes nothing
- A [bundle SBOM](Bundle-SBOMs.md) can say it too, for all its containers. When both say something, the container counts, and the later upload names the difference

## mark

Says which builds are in use. It reads one [environment SBOM](Environment-SBOMs.md) for **each** environment and cluster. The key is for "Marking builds in use":

```bash
vardhall mark --environments ./environments --hub https://vardhall.example.com --dry-run
```

- **Look first at the containers that it lists as not checked.** One that was uploaded under another name looks unused
- Remove `--dry-run` to apply the changes. It is safe to repeat, but not while SBOMs are uploaded
- **A container that nobody uses becomes inactive,** and is not checked any more, unless it is the newest build of its name or its line, or one of the newest bundles delivers it. Dependency-Track deletes it after 30 days, with the decisions made there
- Applications follow the containers that ship them. An unused one stays active, because it can also run outside of a container, where Vardhall does not see it. **Only when that never happens,** use `--deactivate-applications`. Unused
  applications and bundles then become inactive too, and are deleted after 30 days
- `--remove <name>` says that an environment does not exist any more. It is needed once
- A file that is older than two days is not trusted. `--max-age-days` changes that
- To end a version line, add the tag `prune` to its newest build in Dependency-Track
- It ends with 2 when something needs attention, such as a missing file
- The first run can take minutes. When a proxy gives up before the answer, Vardhall still finishes, and its log has the result
- **Limit:** a container is found by its tag, and its digest is not compared. When a tag is pushed again with other content, upload its SBOM again, or the pages show the old content

## ls

Shows an environment, a cluster, a bundle or a container with everything inside. The key is for "Reading":

```bash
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

- With a `/` at the end, a path is a folder: `environments/contoso/` lists all environments of Contoso, and `bundles/contoso-suite/` all versions of that bundle
- `--holders` shows the other direction: what leads to an item, up to the environments
- Upper and lower case are the same in a name, and different in a version
- In a version, write `%2F` for `/`. Everywhere, write `%25` for `%`. The command prints paths as it accepts them
- `no SBOM` means that nothing about it was ever checked, and `inactive` that nobody looks for new vulnerabilities in it. `applications not known` means that nothing says what this container ships, but something does for
  another version of it, also from another registry. `no version` means that Dependency-Track has an entry without one, so its path is a folder
- A bundle is shown in an environment when it is active and **all** its containers run there, or in its cluster. The containers of the others are shown without a bundle
- A cluster without [its SBOM](#a-kubernetes-cluster) is listed as an environment
- It reads the builds as they are now, so a page can be up to five minutes behind

## affected

Shows the active builds that have a vulnerability, and the environments where they run. The key is for "Reading":

```bash
vardhall affected CVE-2026-1000 --hub https://vardhall.example.com
```

- It also searches the other numbers of the same problem, such as its GHSA number, when Dependency-Track [knows them](Hub.md#which-packages-are-compared). JVN never names a CVE number, so search for both
- **It ends with 2 when nobody knows the number.** That does not mean that nothing is affected
- When a plugin does not answer, the search fails, because a short list would look complete
- A container without an environment is not marked as in use
- Obsolete builds are listed apart. They are not checked any more, so there can be others
- What was suppressed in Dependency-Track, or could not be checked, is left out
