# Expiry

What nobody uploads, reports or renews any more is probably obsolete. So everything counts for some time only, 30 days [by default](Limits.md). The pages say what ends.

An administrator chooses on the page "Limits" what happens then:

| Mode | What it does |
| --- | --- |
| Only count (default) | The pages say what is over. Nothing changes in Dependency-Track |
| On | What is over becomes inactive in Dependency-Track, so nobody looks for new vulnerabilities in it |
| Off | The pages do not say what ends |

**Before you turn it on, compare the lists on the page "Expiry" with what really runs.** Dependency-Track deletes an inactive build 30 days later [with these settings](Commands.md#configure), with the decisions made there.

## What has a time

| Starts the time | Of |
| --- | --- |
| [`vardhall upload`](Commands.md#upload) | The build, or the VM |
| [`vardhall link`](Commands.md#link) | What the command names, in that environment, in that cluster or on that VM |
| [`vardhall renew`](Commands.md#renew) | The build, or everything that was reported for an environment, a cluster or a VM |

- **What is inside counts as long as what holds it.** An environment holds its bundles, a bundle its containers, and a container its applications. Something shared stays until the last one that holds it ends
- The newest build of each name and of each version line stays without a time, and so does everything inside
- A cluster SBOM has no time either, because a cluster has one version. What was reported for the cluster has one
- **A VM has a time,** although its one SBOM is always the newest. It stays while it uploads, while an environment or a cluster has it, or while something was reported on it. The last of these times counts
- `--days 90` gives more time. A later call without it never makes that shorter

A bundle also stays while one of its containers runs or counts by itself, when nothing else says what is inside. This does not hold the rest of the bundle.

So a weekly pipeline that runs `vardhall link` for each environment, each cluster and each VM is enough. One call for one of them is enough too: none needs to know the others. For a delivery that nobody runs yet, use `vardhall renew bundles/contoso-suite/7.1 --days 90`.

## What the pages show

The page "Expiry" lists what ends in the next 7 days ([by default](Limits.md)) and what is over already. The overview, the environment and the build say it too. **Nothing is over before that was shown for the whole 7 days,** also with `--days 1`. Time when Vardhall was stopped does not count.

When a report about an environment, a cluster or a VM is over, something else can run there now. Until somebody takes it away with `vardhall unlink`, its builds are still in use.

Some builds stay although their time is over, because of a doubt, and the page says why:

- Nothing says which [applications are inside](Commands.md#which-applications-are-inside-a-container) of a container that runs, so it could be any of them
- The latest entry of that name has no SBOM, because its upload failed

**An old SBOM is not the same as one that is over.** A VM that an environment has stays checked, but its SBOM can be from before the last updates. The pages call it old when it was made, or last imported, more than 30 days ago ([by default](Limits.md)). Only a new upload helps, and not `vardhall renew`.

## What becomes inactive

With the mode "On", what is over becomes inactive within an hour. This never happens to:

- What runs somewhere, as long as somebody reports it in time, and what is inside of it
- The newest build of each name and of each version line, except for a VM
- Anything, while a build that is needed could not be made active, or while Dependency-Track does not answer

When a cluster has a newer SBOM, its older ones become inactive too. The audit log names each build and each report that is over.

**To bring one back,** use `vardhall renew` with its own path, or `vardhall link` when it runs. This works until Dependency-Track deletes it. After that, upload it again.

## End something now

[`vardhall retire`](Commands.md#retire) does not wait for the time, and works in every mode. It also ends the newest build, and a whole version line.

## After an update

**Servers that were uploaded as a `device` before Vardhall knew VMs** are VMs now. A link that names one as an application names the VM from then on, and the audit log says so. The old entry stays active until the first upload of the VM replaces it, as `vms/<name>`. When Dependency-Track deleted the entry before that, link `vms/<name>`, and take the old path away with `vardhall unlink`. A `device` without an operating system, such as a router, is refused now.

Every active build and every report gets the full time when the new version starts. The first start also takes over the tag `prune` of Dependency-Track: those builds are retired now. An active one stays as long as something that counts has it inside or runs it. After that, it is on the page "Expiry" for 7 days before it becomes inactive, also with the mode "Only count". With the mode "Off", it stays. To keep it, use `vardhall retire --undo`. **After that, a tag set there by hand does nothing.** Vardhall takes it away, so use `vardhall retire`. The limit `environment-age-days` is gone, and `expiry-days` takes its place with the default.
