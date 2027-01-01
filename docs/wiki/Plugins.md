# Plugins

Vardhall asks plugins for what it does not know itself. Each runs in a container of its own.

| Kind | Answers | Included |
| --- | --- | --- |
| Inventory | Which builds there are, and what is in them. It also stores the SBOMs | [Dependency-Track](#the-plugin-for-dependency-track) |
| Vulnerabilities | What was found in each build, and what was not checked | [Dependency-Track](#the-plugin-for-dependency-track) |
| Support dates | Until when each version of a product is supported | [endoflife.date](#the-plugin-for-support-dates) |
| Fixed versions | In which version the maker fixed a vulnerability | [Ubuntu and .NET](#the-plugin-for-fixed-versions) |
| Platform | What a platform removes, and when | [Kubernetes](#the-plugin-for-kubernetes) |

## Use plugins

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/Hub -- --plugins http://127.0.0.1:5100,http://127.0.0.1:5200,http://127.0.0.1:5300,http://127.0.0.1:5400
```

- **Use only plugins that you trust,** and let only the hub reach them. All of them get the same key, so one could read another
- A plugin that tells a service outside which components you use is off, until `--allow-names-outside <id>` allows it. None of the included ones does
- The builds come from one plugin. When several offer them, the first one in `--plugins` counts
- A vulnerability that several plugins report counts once

Without a certificate, the key and the answers are not encrypted. That is only for the same computer, or a network that nobody else reads. The settings of
[Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints) add a certificate.

## When a plugin fails

- Its last complete answer stays, also after a restart, and every page says from when it is
- When it never answered, the pages say "not known", and never zero
- The page "Plugins" shows the state of each. The hub tries again within 5 minutes, when somebody opens a page
- **"Failed"** means that the plugin gave no answer that can be used. **"Old data"** means that it answers, but says that it could not read a source of its own the last time, so a part
  of its data is old or missing. The same goes for a permission that is missing at its source, except `SYSTEM_CONFIGURATION_READ`, and when Dependency-Track could not load one of its own sources, such as NVD. A plugin that only names something else that is missing, such as a build that was added while it read, is "Working", and "What it says" has the rest
- Administrators can open the details: the cause, the HTTP status, the last and the next attempt, what to do, and what to search for in which log. They never have an address or a key.
  The log of the plugin says more
- A plugin with another version of the contract, or with the id of another one, is not used, and the pages say so

## Kept answers

The database keeps the last answer of each plugin for as long as the plugin says, 30 days at most, so a restart does not ask again. The plugin for Dependency-Track is asked for builds and vulnerabilities after 5 minutes. Right after a restart, a page can be
10 minutes old. The table `plugin_answers` can be emptied at any time.

## The plugin for Dependency-Track

```bash
export VARDHALL_DEPENDENCY_TRACK_KEY=...
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/DependencyTrackPlugin -- --dependency-track https://dependency-track.example.com --urls http://127.0.0.1:5100
```

Its key of Dependency-Track needs only these permissions:

| For | Permissions |
| --- | --- |
| Reading | `VIEW_PORTFOLIO`, `VIEW_VULNERABILITY` and `VIEW_POLICY_VIOLATION`. Without the last one, it says that the components that were not checked are not known |
| Showing on the page "Plugins" that Dependency-Track could not load a source, such as NVD | `SYSTEM_CONFIGURATION_READ`. It shows the settings, but no secret of them. Without it, only the log of the plugin says that this is not known |
| `vardhall upload`, in addition | `BOM_UPLOAD` and `PROJECT_CREATION_UPLOAD` |
| Vardhall, to say which builds are in use | `PORTFOLIO_MANAGEMENT_UPDATE` |

Vulnerabilities that somebody suppressed in Dependency-Track are left out.

### Prepare a Dependency-Track that is only for Vardhall

```bash
export VARDHALL_DEPENDENCY_TRACK_PASSWORD=...
dotnet run --project src/DependencyTrackPlugin -- prepare --dependency-track http://127.0.0.1:8080 --settings config/dependency-track.json --key-file reading-key
dotnet run --project src/DependencyTrackPlugin -- --dependency-track http://127.0.0.1:8080 --key-file reading-key --urls http://127.0.0.1:5100
```

`prepare` runs before each start of the plugin, and waits up to 10 minutes for Dependency-Track:

- A new Dependency-Track has the account `admin` with the password `admin`. It gets the password of the variable. Later runs sign in with it
- It applies the settings like [`vardhall configure`](Commands.md#configure), and loads the sources that were never loaded, instead of waiting for the night
- It makes a new key with the permissions above and writes it to the file. **The key of the run before stops working,** so only one such plugin can run

The plugin itself needs only the file, and never the password.

## The plugin for support dates

It has the dates of about 500 products from [endoflife.date](https://endoflife.date), and links to their makers.

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/EndOfLifePlugin -- --urls http://127.0.0.1:5200
```

- **It is never told what you use.** It downloads everything once a day, and Vardhall compares
- `--endoflife-date <address>` reads a copy of `https://endoflife.date/api/v1/products/full`, for a network without internet access

## The plugin for fixed versions

It has the data that [false alarms](False-alarms.md) need. One container has two plugins:

| Plugin | Gives | From |
| --- | --- | --- |
| Ubuntu security data | The version of each source package that fixed a vulnerability | The [OVAL files of Canonical](https://ubuntu.com/security/oval), one for each release |
| .NET releases | The vulnerabilities that each release of .NET fixed | The [release metadata of Microsoft](https://github.com/dotnet/core/blob/main/release-notes/releases-index.json) |

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/FixedVersionsPlugin -- --urls http://127.0.0.1:5300
```

- **It is never told what you use** either. The first answer takes up to a minute, and the pages do not wait for it
- `--ubuntu-releases jammy,noble,resolute` and `--dotnet-releases 8.0,9.0,10.0,11.0` choose the releases. These are the defaults
- `--ubuntu-security <address>` and `--dotnet-metadata <address>` read a copy of the folders `https://security-metadata.canonical.com/oval/` and `https://builds.dotnet.microsoft.com/dotnet/release-metadata/`

## The plugin for Kubernetes

It says in which release Kubernetes removes an API, from the list of [Pluto](https://github.com/FairwindsOps/pluto/blob/master/versions.yaml).

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/KubernetesPlugin -- --urls http://127.0.0.1:5400
```

- **It is never told what you use** either
- `--list <address>` reads a copy of `https://raw.githubusercontent.com/FairwindsOps/pluto/master/versions.yaml`

## Your own support dates

For a product of your own, or for other dates because of a contract, start the hub with `--support-dates <file>`:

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

- The format is the one of [endoflife.date](https://endoflife.date/docs/api/v1/)
- `name` of a release is the start of the version: "7" is also for 7.1.2, but not for 70
- `identifiers` say which components it is. With `"category": "os"`, an operating system is also found by its name
- `eolFrom` is the last day with security fixes. With `null`, `isEol` says whether it has ended or no end is announced
- **Your dates win.** With the `name` of a published product, only the releases that you list are replaced. With another `name`, your product replaces the published one completely
- A file with a mistake stops the start. A change needs a restart

## Write a plugin

A plugin answers over [gRPC](https://grpc.io), so it can be written in any language. The contract is [plugins.proto](../../src/Plugins/Protos/plugins.proto).

- **A failure is an error, never a short or empty list.** "Nothing was found" and "nobody looked" are different answers
- Check `VARDHALL_PLUGIN_KEY` at every call. It has at least 32 characters
- Never put an address or a key in an answer, not even in an error
- Have an id of your own, and say when you give names of components to a service outside
- Say how long an answer is valid. For fixed versions, also set `confirmed_at`, and a `valid_for` below the `maximum_age` of the question
- One with builds also takes uploads, in parts of 1 MB, and marks. `refusal` has the reason when something is refused for good. `UNAVAILABLE` means that trying again helps
- A server is a build of the kind `BUILD_KIND_VM`. It has no version, and only one SBOM: each upload replaces the one before
- A field can be added to the contract at any time. A change that breaks a plugin needs a new version of it

In .NET, start with `PluginServer` in `src/Plugins`, and add a class to `tests/Plugins.Tests` that inherits `PluginContractTests`. Every plugin has to pass them.

### A platform of your own

A plugin of the kind "platform" adds a page to the menu, with its name. It gives the start of the package URLs of its platform, such as `pkg:generic/my-cloud/`, and everything that is deprecated, retired or will be retired.

- Its id is in the address of the page, so it has only small letters, digits, points and hyphens
- The end is a **release** or a **day**. Only for Kubernetes does Vardhall know which release you run, so for another platform with releases nothing is called retired
- When only a part of the users is affected, say so. The page then writes "may be affected"
- An answer with a mistake is not used at all, and the last good one stays
- When two platforms claim the same package URLs, the first one in `--plugins` gets them. The ones of Kubernetes are reserved
