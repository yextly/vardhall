# False alarms

A source of vulnerabilities can be wrong about a component. Vardhall compares each finding with what the maker of the component says. When the maker proves that the installed version
does not have it, the finding leaves the open list. The rules are fixed, so the same data always give the same result.

| Check | Setting | A finding is a false alarm when all of this is true |
| --- | --- | --- |
| Ubuntu packages that Canonical already fixed | `ubuntu-fixed` | The SBOM says which source package and which release of Ubuntu it is. Canonical fixed the CVE in this version of the package, or in an earlier one. The software has the same version as in the fixed package, because a package of another repository does not have the patch |
| Final versions of .NET where only the previews have it | `dotnet-previews` | It is a runtime in the first final version, such as 11.0.0. NVD lists only previews of it, and no range that contains it. Microsoft fixed the CVE in this version or in a preview |

The data come from the [plugin for fixed versions](Plugins.md#the-plugin-for-fixed-versions). Without it, nothing is a false alarm. When it fails, or a maker does not answer it, the last
data count for 7 days. After that, everything that depends on them is open again, because a maker can withdraw a fix. An administrator can change both ages, this one and the one of the answers about vulnerabilities, on the page
[Limits](Limits.md).
When only one release of Ubuntu or .NET cannot be read, only its false alarms are open again, and the page "Plugins" says why.

## Settings

Both checks are on. Each has a mode, as an option of the hub such as `--false-alarms:ubuntu-fixed=count`:

| Mode | Effect |
| --- | --- |
| `on` | A false alarm leaves the open list |
| `count` | It stays open and is marked, so you can look at the result first |
| `off` | Nothing is compared |

A name or a mode that does not exist stops the start. The page "Plugins" shows each check with its mode and its numbers.

## Where they are

- The page "Vulnerabilities" has a filter for them, and the page of each vulnerability shows the proof with a link to the maker
- Open ones, those with a decision and false alarms together are everything that was found
- **Nothing is stored.** They are worked out at each reading, so one comes back by itself when the data change
- The search, the difference between two builds and `vardhall affected` still show them

## What is never a false alarm

- **What attackers use,** also when another source says so under a linked number. It stays open and is marked "Probably a false alarm". A person confirms it with a [decision](Web-UI.md#decisions-about-vulnerabilities)
- Everything, while the answer of a plugin that can know vulnerabilities is missing or too old, because it could say that attackers use it. The pages say so. This is the case when:
  - It did not answer yet, for example after a start without a database. A plugin container that never answered counts too, because nobody knows what is in it
  - It does not answer any more, and its last answer is older than 7 days
  - Vardhall does not use it, because another plugin has the same id, or because it has another version of the contract and its earlier answer is missing or older than 7 days
- Everything, until Dependency-Track has loaded the list of what attackers use. Without it, nobody knows. The page "Plugins" says how many stay open for this reason
- What another source reports in the same build without being proven wrong, also under the name of the source package. Only findings of NVD can be wrong in these two ways
- What Canonical lists as still affected, also in a part only, or fixes only with Ubuntu Pro
- What is missing something: the release, the source package, a CVE number, or the data of the maker
- What two makers say differently. For example, Microsoft can name a version as fixed that is in a range of NVD

## Limits

- The SBOM does not say which repository a package comes from. A package that somebody else rebuilt, with the same version of the software and a higher number of the package, looks like a newer
  one of Canonical
- Vardhall sees that Dependency-Track has loaded the list of what attackers use, but not how old it is. When its download fails for a long time, a new entry is missing
