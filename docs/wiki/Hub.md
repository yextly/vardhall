# Hub

The hub is the part of Vardhall that people and pipelines reach. It has the pages, the accounts and keys, and knows what is in use. The checking is done by [plugins](Plugins.md), and Dependency-Track is behind one of them.
Nobody else needs an address or a key of Dependency-Track, except for [`vardhall configure`](Commands.md#configure), and for whoever [ends a version line](Environment-SBOMs.md#what-stays-checked) there.

## Settings of Dependency-Track

[The recommended settings](../../config/dependency-track.json), which `vardhall configure` applies:

| Setting | Value | Why |
| --- | --- | --- |
| Package registries | None | They would receive the name of every package, the internal ones included |
| Analyzers | Only the internal one | The others send component names to outside services |
| Usage data | Off | |
| Vulnerability sources | NVD, and OSV with aliases, for the [packages below](#which-packages-are-compared) | NVD alone does not know packages by their name |
| Daily figures | Kept for 7 days | They are most of the storage. Trends are lost after that |
| Obsolete entries | Deleted after 30 days | See [what stays checked](Environment-SBOMs.md#what-stays-checked) |
| Policies | Three with the state "warn", and one with "info" | Dependency-Track shows a component it could not check like a safe one. The three report it, and one of them names the [packages that are not compared](#which-packages-are-compared). The fourth names what no public source can know, such as your own projects. [Bundles](Bundle-SBOMs.md) are left out, because their content has SBOMs of its own |

### Which packages are compared

**Only these packages are compared by their name:**

- Libraries: NuGet, npm, Java (`Maven`), Python (`PyPI`) and Go
- Packages of an operating system: Ubuntu, Debian and Alpine

For others, such as Rust, first add [the ecosystem](https://osv-vulnerabilities.storage.googleapis.com/ecosystems.txt), such as `crates.io`, to `ecosystems` in the settings. Without it, little or nothing is found in them,
and the pages show them as "Not checked".

- `vardhall configure` writes the list of compared packages into the policy, in place of `$COMPARED_PACKAGES`. So run it again after a change of `ecosystems`, and then load OSV in Dependency-Track, or wait until 03:00 UTC. **Until it is loaded, the new kinds are shown as "Clean".** The list counts for an SBOM that is there from its next daily check on
- When you turn on another source or analyzer that knows more packages, add them in the expression of the policy: `!($COMPARED_PACKAGES + ["pkg:rpm/redhat/"]).exists(...)`
- A package that only has a CPE, and no such name, can be found in NVD. It is still "Not checked", because tools often guess the CPE
- An `ecosystem` whose records Dependency-Track cannot use, such as `openEuler`, stays "Not checked"
- **A package with a name that the source does not use is still shown as "Clean",** and so is one without a version, or of a release that the source does not have

Loading these takes about ten minutes the first time, most of it for Ubuntu, and NVD comes on top. Remove from the list what you do not have.

**Java, Python, Go, Debian and Alpine are in the list only after 0.2.0.** What an update brings:

- With a Dependency-Track of your own: nothing, until you run [`vardhall configure`](Commands.md#configure) with the new file
- With `ecosystems` of your own in `dependencyTrack.settings` of the Helm chart: your list stays, and the rest of the new file comes by itself. So what is not in your list is shown as "Not checked"
- With a file of your own, such as `own/dependency-track.json`: nothing. Add what you need, and take the policy "Not checked: no vulnerability data for this type" from the new file. With the old one, packages that nobody compared are shown as "Clean"
- With the Helm chart or the Compose project for one server, when you installed it from the source before: the new list by itself

The new kinds are loaded at 03:00 UTC, and the builds that are there get their new vulnerabilities within about a day after that.

**Problems of Ubuntu, Debian and Alpine have numbers of their own,** such as `UBUNTU-CVE-2024-2511`. Dependency-Track 5.2.3 does not connect them to `CVE-2024-2511`, but Vardhall does:

- The pages show them under the CVE number, and the search finds them under both
- Vardhall asks Dependency-Track whether attackers use the CVE number
- **The likelihood is known only when another source reports the same CVE number.** Without it, no [rule](Rules.md) and no exception hides the problem
- New ones often have no severity yet. No rule hides them then, but the same CVE number of another source is judged by its own severity
- Announcements such as `DSA-5764-1` or `USN-6663-1` do not have the CVE number in their own. They stay apart, and nobody says when attackers use them

For libraries, the other numbers of a vulnerability, such as GHSA for a CVE, are known only with `aliasSyncEnabled`, which these settings turn on.

## Upload without the command

A pipeline that cannot run `vardhall` sends the same requests itself, with a key for "Uploading SBOMs". It needs `curl` and `jq`.
**Nothing adds the missing names then,** so run [`vardhall enrich`](Commands.md#enrich) on the SBOM of a container, a server or a cluster first. Without it, problems are missed, and a cluster is refused:

```bash
hub=https://vardhall.example.com/api/v1/uploads
send() {
  curl --silent --show-error --fail-with-body --retry 5 --retry-connrefused -H "Authorization: Bearer $VARDHALL_HUB_KEY" -o answer.json "$@" \
    || { cat answer.json; exit 1; }
}

gzip -c app.cdx.json > app.cdx.json.gz
send -H "Content-Type: application/json" -H "Content-Encoding: gzip" --data-binary @app.cdx.json.gz "$hub?name=shop-service&version=1.4.0&latest=true"
id=$(jq -r .id answer.json)

# About ten minutes at most
for _ in $(seq 20); do
  send "$hub/$id?wait=30"
  state=$(jq -r .state answer.json)
  [ "$state" = Running ] || break
done
echo "$state"
[ "$state" = Completed ]
```

| Answer to the second request | Meaning |
| --- | --- |
| `{"state":"Running"}` | Not imported yet |
| `{"state":"Completed"}` | Imported |
| `{"state":"Failed"}` | Not imported. The log of Dependency-Track has the reason. Upload a valid SBOM under the same version, because an empty entry can be left, which looks safe |
| `403` | The key is for something else, or the id is not a complete one |
| `404` | There is no such upload, or its import ended too long ago. Dependency-Track forgets it after a day, unless it is set up otherwise |
| `424` | A plugin failed, and trying again does not help |
| `503` | A failure that can pass. Try again |

- `wait` is optional. The answer then comes at the end of the import, or after that many seconds, 30 at most
- For a container, `&contains=applications%2Fshop-cart%2F3.1.0` names an application inside, once for each. `notes` in the first answer then says where a bundle differs
- For a [VM](Commands.md#a-vm-has-no-version), leave out `version` and `latest`, and write `device` as the type of `metadata.component`. Syft writes `file` there
- Encode the name and the version for a URL, such as `%2F` for `/` and `%2B` for `+`
- Most errors have their cause in `reason`
- **Accepted is not imported.** Always ask for the state, and repeat an upload when the hub was not reachable

## Technology

C# on .NET 11 with PostgreSQL. The pages are Blazor WebAssembly in `src/Web.Client`, and `src/Hub` serves them. They load nothing from other servers, and the browser never gets a key or an address of a plugin.

## Planned

| What | How |
| --- | --- |
| Azure | A [platform](Plugins.md#a-platform-of-your-own). The services in use are read from Bicep, ARM and Terraform files, or from Azure with a role that only reads |
| Passkeys | They replace the authenticator app |
