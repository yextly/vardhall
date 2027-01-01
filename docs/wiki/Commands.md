# Commands

`vardhall <command> --help` lists all options.

- The commands that talk to Vardhall need `--hub` and a [key](Sign-in.md#keys) in `VARDHALL_HUB_KEY`. Each says below which key
- They end with 0 when all went well, and with 1 when they failed. `link`, `renew`, `retire` and `affected` can also end with 2

## collect

Makes the SBOM of a .NET application from the output of `dotnet publish`. Single-file executables work too:

```bash
vardhall collect --dotnet ./publish --out app.cdx.json
```

- A library that is no known package is listed as **not identified**, and never left out
- A shared runtime is listed with the lowest version that the application accepts. The installed one is in the SBOM of the container
- **Limit:** files are compared with `deps.json` by their path. A library that was replaced or removed after the publish is still listed as the original package

## enrich

Some tools use names under which nobody publishes vulnerabilities. Then nothing is found, and the build looks safe. This command adds the published names.

**[`vardhall upload`](#upload) does the same by itself,** and leaves your file as it is. Use `enrich` to see or keep the SBOM with the added names, or when something else [uploads it](Hub.md#upload-without-the-command). When another computer uploads the result, `vardhall upload --no-enrich` adds nothing to it.

### A container

```bash
export SYFT_FILE_METADATA_SELECTION=none
syft my-image --output cyclonedx-json=image.cdx.json
vardhall enrich --sbom image.cdx.json --out image.cdx.json
```

- It adds the nuget.org name of a .NET runtime that a Linux distribution built, and the source packages of Ubuntu, Debian and Alpine. The original entries stay
- It leaves out the second description of an Ubuntu kernel, see [a VM](#a-vm)
- It removes NuGet names that cannot exist, which Syft guesses from the product name of a file. These libraries count as not identified
- `SYFT_FILE_METADATA_SELECTION=none` leaves out the list of every single file. Nothing is found in it, and it takes a lot of storage
- The [recommended settings](#configure) load the vulnerabilities of Ubuntu, Debian and Alpine. Ubuntu alone is about 1 GB the first time.
  Packages of Alpine "edge" are not compared, only those of its releases.
  In `ecosystems`, do not name a single release, such as `Ubuntu:24.04:LTS`: those files are old or missing, and a missing one stops Dependency-Track 5.2.3 from loading the rest

### A VM

Run this on the server itself, physical or virtual. It was tried with Syft 1.58.0 on Debian:

```bash
sudo env SYFT_FILE_METADATA_SELECTION=none syft dir:/ --output cyclonedx-json \
  --exclude ./proc --exclude ./sys --exclude ./run \
  --exclude ./var/lib/docker --exclude ./var/lib/containerd --exclude ./var/lib/containers \
  --exclude ./var/lib/kubelet --exclude ./var/lib/rancher/k3s/agent/containerd \
  --exclude ./var/snap/docker/common --exclude ./var/snap/microk8s/common \
  --exclude './**/.local/share/docker' --exclude './**/.local/share/containers' \
  --exclude ".$(readlink -f "$(command -v syft)")" > web-01.cdx.json
vardhall enrich --sbom web-01.cdx.json --out web-01.cdx.json --root /
vardhall upload --sbom web-01.cdx.json --type vm --name web-01 --hub https://vardhall.example.com
```

- **What it leaves out:** `/proc` and `/sys`, the disks of containers (Docker, containerd, Podman, Kubernetes, K3s and MicroK8s), and Syft itself, which has about 300 libraries. Otherwise, their packages count as those of the server.
  The containers need [SBOMs of their own](#a-container)
- **Leave out more when you have it:** container disks in another folder, such as the one that `docker info --format '{{.DockerRootDir}}'` prints, backups, and network drives. Each path starts with `./`
- **`--root /` is for snaps.** Syft does not write from which release of Ubuntu the packages inside a snap are, and then problems that were fixed long ago are reported for them. `enrich` reads it in `/snap`.
  Without the option, it knows the release only for the base snaps of Ubuntu, such as `core22`, and names the others.
  A snap with a release out of standard support, such as `core20`, gets none: for these, Ubuntu names the fixes as those of Ubuntu Pro, and Dependency-Track 5.2.3 would not find them
- **The kernel of Ubuntu is there once.** Syft also lists the file in `/boot` and its modules, about 6,000. They are compared with the original Linux, which does not know what Ubuntu fixed. `enrich` leaves them out when the package for exactly this kernel is there, such as `linux-modules-7.0.0-1024-azure`.
  **Both stay when its problems could be missed otherwise,** and then there are false alarms: with a release out of standard support, with the kernels that only Ubuntu Pro has, such as those for FIPS, with a kernel that is not from Ubuntu or that Vardhall does not know yet, with one that stayed after an upgrade to another release, and with other distributions.
  A kernel that you built from the source of Ubuntu counts as the one of Ubuntu, with the version that you gave it.
  Modules from other packages stay too, such as ZFS and the drivers of NVIDIA
- **Problems that Ubuntu fixes only for Ubuntu Pro are not found** in packages with a release, those of the server included, because Dependency-Track 5.2.3 cannot compare them. In a release that is still supported, these are some packages of "universe", and the kernels that only Ubuntu Pro has
- Repeat it, such as every night, because the packages change. **Without a new upload, the pages say that the SBOM is old,** 30 days [by default](Limits.md) after it was made or last imported
- **[Link](#link) it to its environment,** such as with `vardhall link environments/contoso/test vms/web-01`. Without that, it is in use, but nobody knows where: the pages say "No known environment"
- **Of the systems, only Ubuntu, Debian and Alpine are compared with the recommended settings.** A server with another distribution shows few or no vulnerabilities until you [add its ecosystem](Hub.md#which-packages-are-compared)
- Compare the number of packages once with `dpkg --list` or `rpm --query --all`
- Windows servers were not tried

### A Kubernetes cluster

```bash
trivy k8s cluster-1 --format cyclonedx --skip-images --disable-node-collector --output cluster.cdx.json
vardhall enrich --sbom cluster.cdx.json --out cluster.cdx.json
vardhall upload --sbom cluster.cdx.json --name cluster-1 --version 1.33.4 --latest --hub https://vardhall.example.com
```

`cluster-1` after `trivy k8s` is a context of your kubeconfig. With these two options, [Trivy](https://github.com/aquasecurity/trivy) only reads. The images need SBOMs of their own.

- **Use the name of the cluster in the [environment SBOMs](Environment-SBOMs.md) as `--name`,** the version of Kubernetes as `--version`, and always `--latest`. `vardhall link` then connects it with
  its environments
- Upload it again when nodes change, such as every night. After an update of Kubernetes, only the new version counts
- What has no published name, such as etcd or the operating system of a node, is shown as not checked. For the packages of a node, [describe it as a VM](#a-vm), and [link](#link) it to the cluster
- **EKS, GKE and OpenShift are not supported,** because they fix problems without changing the version. On AKS, a problem that a hotfix solved can still be reported

## apis

Kubernetes removes old APIs, and a chart that still uses one can no longer be installed. This lists the APIs of a rendered chart:

```bash
helm template shop ./charts/shop > rendered.yaml
vardhall apis --manifests rendered.yaml --name shop --version 1.4.0 --out shop-chart.cdx.json
```

- Upload the file like any other SBOM. The page [Kubernetes](Web-UI.md#kubernetes) then says which APIs Kubernetes retires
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
- Run it after an update of Vardhall too, with the new file, because the recommended settings can change. When you have a changed copy, make your changes in the new file again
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
| `--name`, `--version` | For a container, the repository **with its registry**, and the tag. Otherwise Vardhall does not know that it is the one that an environment runs |
| `--latest` | This is the newest build of that name. Leave it out for a fix of an older version. It counts only the first time a version is uploaded |
| `--line 1.4` | The version line of the build. The newest build of each line stays checked, also when nobody uses it yet. It counts only the first time too |
| `--contains applications/shop-cart/3.1.0` | Only for a container: an application inside, by the [path](#ls) of its name and version. Repeat it for each one |
| `--no-enrich` | Adds no names. For an SBOM that [`vardhall enrich`](#enrich) has changed before, such as on another computer. **Without the names, problems are missed,** and a cluster is refused |

- **It adds the missing names first,** as [`vardhall enrich`](#enrich) does, and says which. Your file does not change, and an SBOM that was enriched before gets nothing twice
- It ends with 0 only when Dependency-Track has imported the SBOM, which it waits for, about ten minutes at most
- **A failed upload can leave an empty entry, which looks safe.** The message says so. Upload a valid SBOM under the same version
- It says until when the build [counts by itself](Expiry.md). The same upload again starts the time again
- An SBOM without components is refused
- The limit is 100 MB with the added names, and 30 MB when it is compressed for the way to Vardhall. A proxy in between can allow less

### A VM has no version

```bash
vardhall upload --sbom web-01.cdx.json --type vm --name web-01 --hub https://vardhall.example.com
```

- **`--type vm` says that the SBOM is about a server,** virtual or physical. To Syft, a server and a folder look the same. An SBOM whose subject has the type `device` is stored as a VM without the option
- **There is only the newest SBOM.** Each upload replaces the one before, so `--version`, `--latest`, `--line` and `--contains` are refused. The pages read the operating system from the SBOM
- Refused is also an SBOM without an operating system or its packages, because it would look safe, one that is older than the last one, one that does not say when it was made, and one that says it is about something else
- An environment, a cluster and a VM cannot have the same name. Upper and lower case are the same
- When the SBOM is much shorter than the ones before, the command and the page of the VM say so
- In Dependency-Track, the VM has the version `(vm)` and the type `DEVICE`

### Which applications are inside a container

Vardhall cannot look into a container, so somebody has to say it. **Without that, it does not know where an application runs.** The build of the container knows it best:

```bash
vardhall upload --sbom image.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest \
  --contains applications/shop-cart/3.1.0 --contains applications/shop-reports/2.0.0 --hub https://vardhall.example.com
```

- Each application is uploaded by its own build, with an SBOM of its own. Until then it is shown as not checked. The order does not matter
- **Give all of them each time.** The last list replaces the one before. An upload without `--contains` changes nothing
- A [bundle SBOM](Bundle-SBOMs.md) can say it too, for all its containers. When both say something, the container counts, and the later upload names the difference

## link

Says what runs in **one** environment or cluster, or on one VM, and nothing about the others. So each deployment can report for itself. The key is for "Reporting what runs":

```bash
vardhall link environments/contoso/test clusters/cluster-1 bundles/contoso-suite/7.1 --hub https://vardhall.example.com
vardhall link environments/contoso/test --from contoso-test.cdx.json --hub https://vardhall.example.com
vardhall link environments/contoso/test vms/web-01 --hub https://vardhall.example.com
vardhall link vms/web-01 containers/registry.example.com/web/shop/1.4.0 applications/shop-reports/2.0.0 --hub https://vardhall.example.com
```

- The first [path](#ls) is the environment, the cluster or the VM. A new one is created. The others say what runs there: bundles, containers, applications such as Helm charts, VMs, and for an environment its cluster
- **An environment or a cluster can have many VMs,** and a new one replaces none. A VM can be in more than one. What runs on it counts wherever it is. On a VM, there can be no other VM and no cluster
- **A bundle brings its containers and their applications.** What a cluster runs counts for each environment on it
- **A new version of a bundle replaces the old one,** and a new cluster the old cluster. Everything else stays, also another version of the same container, until `unlink` takes it away
- **`--running` reads what Kubernetes or Docker lists,** see [below](#what-kubernetes-or-docker-runs)
- `--from` reads an [environment SBOM](Environment-SBOMs.md) with all containers. When it is complete, containers that it does not list are not there any more. Bundles and applications stay
- What it names counts there [for 30 days](Expiry.md) by default, so repeat it, for example each week. `--days 90` gives more time
- `--dry-run` shows what would change
- **Look at what it lists as not checked.** That runs there and has no SBOM. One that was uploaded under another name is named too
- When one path is wrong, nothing is saved. It is safe to repeat, and calls for different environments can run at the same time
- It ends with 2 when something needs attention, such as an incomplete file or a similar name
- `vardhall ls` shows the change at once, and the pages after five minutes at most. Vardhall then tells Dependency-Track which builds need checks, and tries it again every hour when that fails
- **Limit:** a container is found by its tag, and its digest is not compared. When a tag is pushed again with other content, upload its SBOM again, or the pages show the old content

### What Kubernetes or Docker runs

Nobody has to write the paths of the containers. `link` takes them from the list that Kubernetes or Docker prints, and adds what its short names leave out: `traefik` becomes `docker.io/library/traefik`.

```bash
kubectl get pods,cronjobs --namespace shop --output json | vardhall link environments/contoso/test --running - --hub https://vardhall.example.com
docker ps --no-trunc --format json | vardhall link vms/web-01 --running - --hub https://vardhall.example.com
```

- `-` reads the input. The name of a file works too, also one that Windows PowerShell wrote
- **Only the names of the images are sent.** The list of Kubernetes can have passwords in the settings of a container, so do not keep the file
- Vardhall never connects to your cluster. You choose what the list has, such as one namespace for an environment
- **For a cluster, take only the namespaces that all its environments share,** such as the one of the ingress. What a cluster runs counts for each environment on it. `--all-namespaces` is right only for a cluster with one environment
- What has ended is left out. The first containers of a pod (`initContainers`) count as long as the pod is there, and a cron job while it is not suspended, although it has no pod between two runs
- **An image without a tag cannot be found,** such as `redis@sha256:…`, or one that lost its name. The command names it and ends with 2. When no image has a tag, nothing is linked, and it ends with 1
- A short name such as `redis:8` is from Docker Hub. When the node names another registry for it too, both are linked. The one without an SBOM shows as not checked, and the command names the similar one and ends with 2. The full name of the image in the pod avoids it
- `docker ps` needs `--no-trunc`. Otherwise it can show an image without a tag as if it were `latest`, so the command refuses that list
- It also reads `docker inspect`. The list of Podman has a similar form, and was not tried
- Other paths can follow, such as `clusters/cluster-1`, but not with `--complete`

**Nothing is taken away.** What is not in the list stays until its time is over. So several calls can each report a part, such as one namespace each.

**With `--complete`, the list is everything:** containers that it does not have are taken away. Bundles, applications, VMs and the cluster stay. Use it only when one list has all containers of that place, and only when it was written without an error:

```bash
set -e
trap 'rm -f running.json' EXIT
kubectl get pods,cronjobs --namespace shop --output json > running.json
vardhall link environments/contoso/test --running running.json --complete --hub https://vardhall.example.com
```

- **Not with `|`:** when `kubectl` may not read the cron jobs, it still writes the pods, and the command cannot see that something is missing
- The list counts from the time of the file, and with `-` from now. **A copy or a download can get a new time,** and then an old list looks new. So make the list in the same step
- With an image that has no tag, or an empty list, nothing is taken away

## unlink

Says that something does not run there any more, or that a VM is not there. The key is the same:

```bash
vardhall unlink environments/contoso/test containers/registry.example.com/web/shop/1.4.0 --hub https://vardhall.example.com
```

An environment without anything is gone. The builds stay, and stay checked.

## renew

Starts the [time](Expiry.md) of something again, 30 days by default. The key is for "Reporting what runs":

```bash
vardhall renew environments/contoso/test --hub https://vardhall.example.com
vardhall renew bundles/contoso-suite/7.1 --days 90 --hub https://vardhall.example.com
```

- For a build, that is its own time. Everything inside stays as long
- For an environment or a cluster, it is all that was reported there. **Use it only when that still runs.** What its cluster shares has to be renewed with the path of the cluster
- For a VM, it is what was reported on it, and its own time. What runs on it is not renewed with the path of its environment. **It does not make the SBOM newer**
- A [path](#ls) with a `/` at the end renews everything that starts with it
- What is over in an environment is not renewed. The command names it, and ends with 2. When it still runs, use `vardhall link`
- An inactive build becomes active again when its own path is given. A folder leaves it out, and names it
- A build without an SBOM, or one that is [retired](#retire), is refused
- `--days` can be 1 to 365. The time never becomes shorter
- `--dry-run` shows what would change. When one path is wrong, nothing is saved

## retire

Ends something now, without waiting for its [time](Expiry.md). The key is for "Retiring what is obsolete":

```bash
vardhall retire bundles/contoso-suite/6.0 --hub https://vardhall.example.com
vardhall retire bundles/contoso-suite/ --line 26.2 --hub https://vardhall.example.com
vardhall retire environments/contoso/test --hub https://vardhall.example.com
```

- **A build** becomes inactive in Dependency-Track, also when it is the newest one. What is inside keeps its own time. Dependency-Track deletes the build later, with the decisions made there
- **An environment** is gone, with everything that was reported for it. Its builds stay until their own time is over
- **A cluster** is gone too, and its SBOMs become inactive. Retire its environments first, or in the same call
- **A VM** is the same: with what was reported on it, and its SBOM. Take it out of its environments and clusters first
- **What is still needed is refused,** and the command says by what: an environment, or another build that has it inside. Then nothing changes. `vardhall unlink` says that something does not run any more
- `--line 26.2` retires all builds of a version line. A build that is uploaded to it later counts again
- A path with a `/` at the end is a folder. The command only shows what is in it and ends with 1, until you add `--recursive`. `--undo`, and `--line` for one product, do not need it
- `--undo` takes it back for a build, or for the SBOM of a cluster or VM, until Dependency-Track deletes them. What ran there has to be linked again
- `vardhall link` takes it back too for what it names, because what runs has to be checked. What a bundle that somebody needs has inside is checked anyway. `vardhall renew` and `vardhall upload` refuse a retired build
- It ends with 2 when something needs attention, such as a container that runs and nobody knows what is inside
- `--dry-run` shows what would change. It is safe to repeat

## ls

Shows an environment, a cluster, a VM, a bundle or a container with everything inside. The key is for "Reading":

```bash
vardhall ls environments/contoso/test --hub https://vardhall.example.com
```

```text
environments/contoso/test
  clusters/cluster-1  (until 2027-01-29, renewed 2026-12-30 by Key test pipeline)
    containers/registry.example.com/ingress/4.2.0  (until 2027-01-29, renewed 2026-12-30 by Key cluster pipeline)
  bundles/contoso-suite/7.1  (until 2027-01-29, renewed 2026-12-30 by Key test pipeline)
    containers/registry.example.com/web/shop/1.4.0
      applications/shop-cart/3.1.0
      applications/shop-reports/2.0.0  (no SBOM)
```

Everything has one path:

| Path | Names |
| --- | --- |
| `environments/<name>` | An environment |
| `clusters/<name>` | A cluster |
| `vms/<name>` | A [VM](#a-vm), virtual or physical |
| `bundles/<name>/<version>` | A bundle |
| `containers/<registry and repository>/<tag>` | A container |
| `applications/<name>/<version>` | An application, or a chart |

- With a `/` at the end, a path is a folder: `environments/contoso/` lists all environments of Contoso, and `bundles/contoso-suite/` all versions of that bundle
- `--holders` shows the other direction: what leads to an item, up to the environments
- Upper and lower case are the same in a name, and different in a version
- In a version, write `%2F` for `/`. Everywhere, write `%25` for `%`. The command prints paths as it accepts them
- `no SBOM` means that nothing about it was ever checked, and `inactive` that nobody looks for new vulnerabilities in it. `retired` means that somebody [ended](#retire) it. `applications not known` means that nothing says what this container ships, but something does for
  another version of it, also from another registry. `no version` means that Dependency-Track has an entry without one, so its path is a folder
- A bundle is shown in an environment when it is active and **all** its containers run there, or in its cluster. The containers of the others are shown without a bundle
- A bundle that was [linked](#link) is shown always, and one that was not only as the line above says
- `until` is the last day that a report counts, or a build that you asked for, and `over` that it is [over](Expiry.md). `stays` means that a build has no last day. The rest counts as long as what holds it. Days are in UTC
- It reads the builds as they are now, so a page can be up to five minutes behind

## affected

Shows the active builds that have a vulnerability, and the environments where they run. The key is for "Reading":

```bash
vardhall affected CVE-2026-1000 --hub https://vardhall.example.com
```

- It also searches the other numbers of the same problem, such as its GHSA number, when Dependency-Track [knows them](Hub.md#which-packages-are-compared), and those of Ubuntu, Debian and Alpine, such as `UBUNTU-CVE-2026-1000`. JVN never names a CVE number, so search for both
- **It ends with 2 when nobody knows the number.** That does not mean that nothing is affected
- When a plugin does not answer, the search fails, because a short list would look complete
- A container that no environment, cluster or VM runs is not shown as in use
- Obsolete builds are listed apart. They are not checked any more, so there can be others
- What was suppressed in Dependency-Track, or could not be checked, is left out
