# Hub

**Vardhall is the hub.** It imports SBOMs, has every component checked for known vulnerabilities and end-of-life dates, and shows which products and environments are affected.
What does the checking are [plugins](Plugins.md). The hub knows only what a plugin can answer, not which product is behind it.

| Part | Does |
| --- | --- |
| The hub | Accounts and keys, products, bundles and environments, what is in use, the pages |
| Plugins for vulnerabilities | Say which components have which vulnerabilities. [Dependency-Track](https://dependencytrack.org) is the first. It was tested on real SBOMs before the choice |
| Plugins for end of life | Say until when a version is supported |
| Plugins for fixed versions | Say which version of a package fixed a vulnerability, so Vardhall recognizes [false alarms](False-alarms.md) |

**Vardhall is the only entry point.** People, pipelines and scripts never get the address or a key of a plugin.

The commands `upload`, `mark` and `affected` talk to the hub, with `--hub` and a [key](Sign-in.md#keys). Only `vardhall configure` talks to Dependency-Track, because it prepares it.
When the hub is down, nobody can upload, so a pipeline has to be able to repeat it.

## Images

The hub and its plugins have an image each. They have no shell, run with an ordinary account and answer on port 8080. No release has published them yet, so build
them from the root of the repository:

```bash
docker build -t vardhall-hub -f src/Hub/Dockerfile .
docker build -t vardhall-dependency-track-plugin -f src/DependencyTrackPlugin/Dockerfile .
docker build -t vardhall-end-of-life-plugin -f src/EndOfLifePlugin/Dockerfile .
docker build -t vardhall-fixed-versions-plugin -f src/FixedVersionsPlugin/Dockerfile .
docker build -t vardhall-kubernetes-plugin -f src/KubernetesPlugin/Dockerfile .
```

- They take the same options and variables as the programs. The [README](../../README.md#run-the-web-pages) lists them
- `vardhall-hub setup --password-file <file>` prepares the database, and brings its tables up to date for a new version. It needs a direct connection, not a
  pooler such as PgBouncer that shares connections between transactions. The file needs a folder that the account with the number 1654 can write to
- They write nothing to their own file system, so it can be read-only, with an empty `/tmp`
- Let only the hub reach the plugins, and only its plugin reach Dependency-Track. The plugin for support dates reaches only endoflife.date, the one for Kubernetes only raw.githubusercontent.com,
  and the one for fixed versions only security-metadata.canonical.com and builds.dotnet.microsoft.com
- `/alive` of the hub says whether it runs, and `/health` whether it reaches its database. [Sign-in](Sign-in.md#is-it-running) says which one is for what

## Settings of Dependency-Track

The settings of Dependency-Track are in [a file](../../config/dependency-track.json), and `vardhall configure` applies them.

| Setting | Value | Why |
| --- | --- | --- |
| Package registries | None | They would receive the name of every package, the internal ones included |
| Analyzers | Only the internal one | The others send component names to outside services |
| Usage data | Off | |
| Vulnerability sources | NVD, and OSV for NuGet, npm and Ubuntu with aliases | NVD alone does not know packages by their name |
| Daily figures | Kept for 7 days | They are most of the storage. Trends are lost after that |
| Obsolete entries | Deleted after 30 days | See [Environment SBOMs](Environment-SBOMs.md) |
| Policies | Three with the state "warn", and one with "info" | Dependency-Track shows a component it could not check like a safe one. The three report it. The fourth names what no public source can know, such as your own projects. [Bundles](Bundle-SBOMs.md) are left out, because their content has SBOMs of its own |

A name that is not the one a vulnerability source uses is not reported by any policy.

## Upload

`vardhall upload` sends the SBOM of a build. It does what a plain request to Dependency-Track leaves to the caller:

- **The names match.** A container is stored under its repository with the registry, and its tag, as the [environment SBOMs](Environment-SBOMs.md) list it
- **A bundle keeps its links.** Dependency-Track drops which container ships an application when the [bundle SBOM](Bundle-SBOMs.md) is not written the right way
- **The build knows which one is the newest.** Only the pipeline can tell a new version from a fix of an old one, so it has to say it
- **Accepted is not imported.** Dependency-Track imports after it answered. The upload succeeds only when the import does
- **What looks safe but was not checked is refused**, such as an SBOM without components. The command checks it before it sends the file, and the hub checks it again
- **A repeated upload replaces only the content.** The tags that say where the build is in use stay

### Without the command

A pipeline that cannot run `vardhall` sends the same requests itself, with a key for "Uploading SBOMs". It needs `curl` and `jq`:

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
- Encode the name and the version for a URL, such as `%2F` for `/` and `%2B` for `+`
- Most errors have their cause in `reason`

## Search

`vardhall affected` answers "which environments are affected?" for one vulnerability. Dependency-Track has a record for each source, and its list of affected
projects does not follow from the CVE to the GHSA number of the same problem. So a search there can say "none" for a problem that is present.

- All names of the vulnerability are searched, also the names of its other names
- A search that stops halfway shows no result, because a short list looks like a complete one
- A number that is not known is reported as such, never as safe

## Products and builds

- A bundle is a collection of products. A product is a collection of Helm charts and containers
- Every build is a release that can reach a customer, so no build is ever deleted. Only its entry in Dependency-Track is removed, 30 days after the
  [environment SBOMs](Environment-SBOMs.md) show that nobody uses it

## Technology

C# on .NET 11, with PostgreSQL. The pages are Blazor, running in the browser with WebAssembly.

## Decided, not built yet

| What | Decision |
| --- | --- |
| Rules | A rule can set vulnerabilities aside without a person looking at each one, such as those of low or medium severity with a [likelihood](Web-UI.md#what-the-words-mean) below 1 %. They are shown as set aside, never as "not affected" |
| Exceptions for vulnerabilities | The [exception for a product without support](Web-UI.md#exceptions-for-products-without-support) covers the vulnerabilities of the product too, future ones included, except those that attackers use or are likely to use |
| Accepted risks | "Risk accepted" opens again when attackers start to use the vulnerability. "Not affected" stays, and is listed for a new look |
| Azure | A [platform](Plugins.md#a-platform-of-your-own) too. The services in use are read from Bicep, ARM and Terraform files, and optionally from Azure with a role that only reads |
| Passkeys | They replace the authenticator app |
