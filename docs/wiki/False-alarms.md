# False alarms

A source of vulnerabilities can be wrong about a component. When the maker proves that the installed version does not have the vulnerability, Vardhall takes it out of the open list.

| Check | Setting | A finding is a false alarm when all of this is true |
| --- | --- | --- |
| Ubuntu packages that Canonical already fixed | `ubuntu-fixed` | The SBOM says which source package and which release of Ubuntu it is. Canonical fixed the CVE in this version of the package, or in an earlier one. The software has the same version as in the fixed package, because a package of another repository does not have the patch |
| Final versions of .NET where only the previews have it | `dotnet-previews` | It is a runtime in the first final version, such as 11.0.0. NVD lists only previews of it, and no range that contains it. Microsoft fixed the CVE in this version or in a preview |

This needs the [plugin for fixed versions](Plugins.md#the-plugin-for-fixed-versions). When it fails, or a maker does not answer, the last data count for 7 days ([by default](Limits.md)). After that, what depends on them is open again.

## Settings

Both checks are on. Change one with an option of the hub, such as `--false-alarms:ubuntu-fixed=count`:

| Mode | Effect |
| --- | --- |
| `on` | A false alarm leaves the open list |
| `count` | It stays open and is marked, so you can look at the result first |
| `off` | Nothing is compared |

## Where they are

- The page "Vulnerabilities" has a filter for them, and the page of each one shows the proof, with a link to the maker
- The page "Rules" says what each check found
- Nothing is stored. One is open again by itself when the data change
- The search, the difference between two builds and `vardhall affected` still show them

## What always stays open

- **What attackers use.** It is marked "Probably a false alarm", and a person confirms it with a [decision](Decisions.md#decisions-about-vulnerabilities)
- What another source reports too without being proven wrong, or two makers say differently
- What Canonical lists as still affected, or fixes only with Ubuntu Pro
- What misses something: the release, the source package, a CVE number, or the data of the maker
- **Everything, while Vardhall cannot know what attackers use.** That is so until Dependency-Track has loaded that list, and while a plugin for vulnerabilities never answered, or not for 7 days. The pages say so

## Known limits

- The SBOM does not say which repository a package comes from. A package that somebody else rebuilt, with the same version of the software and a higher number of the package, looks like a newer one of Canonical
- Vardhall does not see how old the list of what attackers use is. When its download fails for a long time, a new entry is missing
