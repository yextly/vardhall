# Plugins

Vardhall asks plugins for what it does not know itself. Each runs in a container of its own, and answers over [gRPC](https://grpc.io), so it can be written in any language.
The contract is [plugins.proto](../../src/Plugins/Protos/plugins.proto).

| Kind | Answers |
| --- | --- |
| Inventory | Which builds there are, what is in them, and where they run. It also stores new SBOMs, and which builds are in use |
| Vulnerabilities | What was found in each build, and what was not checked |
| Support dates | Until when each version of a product is supported |
| Fixed versions | In which version the maker of a package fixed a vulnerability |
| Platform | What a platform removes, and when. Each platform is a plugin of its own, with an entry in the menu |

A plugin says which kinds it has. Dependency-Track has the first two, because it keeps the SBOMs too.

## Rules

- **A failure is an error, never a short or empty list.** An answer is complete only when the call ends without an error
- **"Nothing was found" and "nobody looked" are different answers.** There is a result for each build, with the reason when it was not checked
- **Every call needs the key of the plugin.** It is in the variable `VARDHALL_PLUGIN_KEY` of both sides, and has at least 32 random characters, such as from `openssl rand -hex 32`
- **An answer has no address and no key in it,** not even when something fails. Those details are only in the log of the plugin, and the key is not even there
- **A plugin that gives names of components to a service outside says so.** It is used only when somebody allows it
- **Each plugin has an id of its own.** A second one with the same id is not used, and the pages say that its data are missing until the settings are corrected
- **A plugin says how long its answer is valid,** so Vardhall can use its [copy](#kept-answers)
- Only Vardhall reaches a plugin. It has no address outside the network

## Use plugins

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/Hub -- --plugins http://127.0.0.1:5100,http://127.0.0.1:5200,http://127.0.0.1:5300,http://127.0.0.1:5400
```

- `--plugins` has the address of each container, with a comma between them. Nothing else is needed for a new source of vulnerabilities
- **Use only plugins you trust.** All of them get the same key, so a plugin that reaches another one could read it. Let only Vardhall reach them on the network
- `--allow-names-outside <id>` turns on a plugin that gives names of components to a service outside, or several with a comma. Without it, Vardhall asks such a plugin for nothing
- The builds come from one plugin. When several offer them, the first one in `--plugins` counts
- A vulnerability that several plugins report counts once, and its page says which plugins report it. A component that one of them checked is checked

## Kept answers

Vardhall keeps the last complete answer of each plugin in its database, for all plugins in the same way. A plugin needs no storage of its own.

| Answer | The plugin for Dependency-Track is asked again after |
| --- | --- |
| Builds, and what was found in them | 5 minutes |
| Components of a build | 30 days, or when it gets a new SBOM |

- Each answer says how long it is valid, 30 days at most. Until then **the plugin is not asked, also after a restart**
- An answer that does not say it is asked for at every reading. The copy is only for the time when the plugin fails
- **A build with a newer SBOM than the kept answer is "not known",** and never without vulnerabilities
- The pages keep a reading for 5 minutes too, so right after a restart data can be 10 minutes old. Every page says when it was read
- Who asks the same at the same moment waits for the same answer
- A search is never kept, because that would record what somebody looked for
- Whether a plugin works is asked at every reading, because the page "Plugins" shows it
- An answer that nobody renewed for 90 days is deleted. The table `plugin_answers` can be emptied at any time
- Without a sign-in there is no database, so a test installation keeps them in memory

## When a plugin fails

- The part of an answer that arrived is dropped. **Its last complete answer stays,** and every page says from when it is. That is also true after a restart
- While a plugin never answered, "no vulnerabilities" is not known, and never zero. What the others found is shown
- A plugin with another version of the contract is not used, and the pages say so
- The page "Plugins" shows the state of each, and the age of its data. A container that never answered has only its place in `--plugins` there, because no page shows an address
- After a failure the pages are read again after 30 seconds, otherwise after 5 minutes. Only the plugins without a valid answer are asked

## The plugin for Dependency-Track

```bash
export VARDHALL_DEPENDENCY_TRACK_KEY=...
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/DependencyTrackPlugin -- --dependency-track https://dependency-track.example.com --urls http://127.0.0.1:5100
```

- The key of Dependency-Track needs these permissions, and no other. They were read from the source of version 5.2.3:

  | For | Permissions |
  | --- | --- |
  | Reading | `VIEW_PORTFOLIO`, `VIEW_VULNERABILITY` and `VIEW_POLICY_VIOLATION`. Without the last one, it says that the components that were not checked are not known |
  | `vardhall upload`, in addition | `BOM_UPLOAD` and `PROJECT_CREATION_UPLOAD` |
  | `vardhall mark`, in addition | `PORTFOLIO_MANAGEMENT_UPDATE` |

- When nobody uploads or marks, give it only the first ones. The two commands then fail and say which permission is missing. The pages work the same
- Vulnerabilities that somebody suppressed in Dependency-Track are left out
- Without a certificate, the key and the answers are not encrypted. That is only for the same computer, or a network that nobody else reads. The settings of
  [Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints) add a certificate
- It has an [image](Hub.md#images) too

## The plugin for support dates

It gives the support dates of about 500 products, and links to the support policy and the release notes of their makers, for the page "End of life". They come from [endoflife.date](https://endoflife.date).

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/EndOfLifePlugin -- --urls http://127.0.0.1:5200
```

- **It is never told what you use.** It gives everything, and Vardhall compares them with the builds
- It downloads one file, and asks once a day whether that changed. It keeps nothing on disk
- When the source does not answer, or something in its file cannot be read, its last good data stays, and the answer says from when it is. It tries again after 15 minutes
- Some releases have ended without a known day, and others have no end announced. The answer tells the two apart
- `--endoflife-date <address>` reads a copy of `https://endoflife.date/api/v1/products/full` at another address, for a network without internet access. The container needs no other address
- It has an [image](Hub.md#images) too

## The plugin for fixed versions

One container has two plugins. Vardhall compares what they say with what was found, and recognizes [false alarms](False-alarms.md).

| Plugin | Gives | From |
| --- | --- | --- |
| Ubuntu security data | The version of each source package that fixed a vulnerability | The [OVAL files of Canonical](https://ubuntu.com/security/oval), one for each release |
| .NET releases | The vulnerabilities that each release of .NET fixed | The [release metadata of Microsoft](https://github.com/dotnet/core/blob/main/release-notes/releases-index.json) |

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/FixedVersionsPlugin -- --urls http://127.0.0.1:5300
```

- **It is never told what you use.** It gives everything, and asks each source once a day whether something changed. When one does not answer, its last good data stays for as long as the question of the hub says. This is 7 days, or the [limit](Limits.md) that an administrator chose
- Vardhall does not use fixes that nobody confirmed for that time, whatever plugin they come from. The question has it in `maximum_age`. A plugin that does not know this field keeps its own age, so fixes are never used for longer than either of the two allows. So a plugin of this kind sets `confirmed_at`, and a `valid_for` of less than that age
- `--ubuntu-releases jammy,noble,resolute` names the releases of Ubuntu, and `--dotnet-releases 8.0,9.0,10.0,11.0` those of .NET. These are the defaults
- `--ubuntu-security <address>` and `--dotnet-metadata <address>` read a copy of the folders `https://security-metadata.canonical.com/oval/` and
  `https://builds.dotnet.microsoft.com/dotnet/release-metadata/`, for a network without internet access. The container needs no other address
- The first answer takes up to a minute, because the files are large. The pages do not wait for it
- It has an [image](Hub.md#images) too

## The plugin for Kubernetes

It says in which release Kubernetes removes an API, for the page "Kubernetes". The list is the one of [Pluto](https://github.com/FairwindsOps/pluto/blob/master/versions.yaml).

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/KubernetesPlugin -- --urls http://127.0.0.1:5400
```

- **It is never told what you use,** and it downloads and keeps its list in the same way as the plugin for support dates
- `--list <address>` reads a copy of `https://raw.githubusercontent.com/FairwindsOps/pluto/master/versions.yaml` at another address. The container needs no other address
- It has an [image](Hub.md#images) too

## A platform of your own

A plugin of the kind "platform" adds a page without a change of Vardhall. It gives the start of the package URLs of its platform, and everything that goes away.

- Its id is a part of the address of the page, so it has only small letters, digits, points and hyphens. The start of the package URLs has a type and a namespace, such as `pkg:generic/my-cloud/`
- The end is a **release** or a **day**. A day is over when it has passed. For Kubernetes, Vardhall knows the [lowest release](Web-UI.md#kubernetes) that you run. For another platform with releases it does not, so nothing is called gone
- When only a part of the users is affected, the entry says so. Then the page writes "may be affected", and never "gone"
- An answer with a mistake, such as two entries with the same id, is not used at all. The last good one stays
- When the starts of two platforms overlap, the one that comes first in `--plugins` is used, and the page of the other one is empty until that is corrected. The start of Kubernetes is reserved for its own plugin
- The name in the menu and the address of the page are the name and the id of the plugin. It sends data, and never pages or pictures

## Your own support dates

For a product of your own, or one with other dates because of a contract, give Vardhall a file with `--support-dates <file>`. It works with and without a plugin.

```json
{
  "result": [
    {
      "name": "acme-gateway",
      "label": "Acme Gateway",
      "identifiers": [{ "type": "purl", "id": "pkg:generic/acme-gateway" }],
      "releases": [
        { "name": "7", "isEol": false, "eolFrom": "2028-06-30" },
        { "name": "6", "isEol": true, "eolFrom": null }
      ]
    },
    { "name": "ubuntu", "category": "os", "releases": [{ "name": "22.04", "isEol": false, "eolFrom": "2032-04-30" }] }
  ]
}
```

- The format is the one of [endoflife.date](https://endoflife.date/docs/api/v1/), so a part of its answer works too
- `name` is the version that the release line starts with: "7" is also for 7.1.2, but not for 70
- `identifiers` say which components it is. With `"category": "os"`, an operating system is found by its `name`, its `label` and its `aliases` too. The page "End of life" names a
  product that nothing identifies
- `eolFrom` is the last day with security fixes. With `null`, `isEol` says whether it has ended or no end is announced
- `links` with `releasePolicy` and `html`, and `latest` of a release with `link`, are optional. Only an address with `https` is shown. Without them, a published product keeps the links of the plugin. It keeps the release notes only when your list names no other newest version
- **Your dates win.** With the `name` of a published product, only the release lines you list are replaced. Under another `name`, your product replaces the published one for its
  identifiers, with all its lines
- A file with a mistake stops the start. A change needs a restart

## Write a plugin

A plugin that looks for vulnerabilities names each build by the id that the inventory gave it. The contract does not send it the list of builds yet.

A plugin with builds also takes uploads and marks. Vardhall sends an SBOM in parts of 1 MB, 100 MB at most, and asks for the end of the import until it is told. When something is
refused for good, the answer has the reason in `refusal`. When it can work a moment later, the call fails with `UNAVAILABLE`, and `vardhall upload` tries again.

In .NET, start with `PluginServer` in `src/Plugins`. It checks the key, describes the plugin, and turns a failure into an answer without details. Then add a class to
`tests/Plugins.Tests` that starts the plugin with some data and inherits `PluginContractTests`. Every plugin has to pass them, also with a source that fails or does not answer.

A field can be added to the contract at any time. A change that breaks a plugin needs a new version of it.
