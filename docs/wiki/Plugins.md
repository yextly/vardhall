# Plugins

Vardhall asks plugins for what it does not know itself. Each runs in a container of its own, and answers over [gRPC](https://grpc.io), so it can be written in any language.
The contract is [plugins.proto](../../src/Plugins/Protos/plugins.proto).

The web pages and the commands `upload`, `mark` and `affected` reach a source only through its plugin.

| Kind | Answers |
| --- | --- |
| Inventory | Which builds there are, what is in them, and where they run. It also stores new SBOMs, and which builds are in use |
| Vulnerabilities | What was found in each build, and what was not checked |

A plugin says which kinds it has. Dependency-Track has both, because it keeps the SBOMs too. A plugin for the end of support comes later.

## Rules

- **A failure is an error, never a short or empty list.** An answer is complete only when the call ends without an error
- **"Nothing was found" and "nobody looked" are different answers.** There is a result for each build, with the reason when it was not checked
- **Every call needs the key of the plugin.** It is in the variable `VARDHALL_PLUGIN_KEY` of both sides, and has at least 32 random characters, such as from `openssl rand -hex 32`
- **An answer has no address and no key in it,** not even when something fails. Those details are only in the log of the plugin, and the key is not even there
- **A plugin that gives names of components to a service outside says so.** It is used only when somebody allows it
- Only Vardhall reaches a plugin. It has no address outside the network

## Use plugins

```bash
export VARDHALL_PLUGIN_KEY=...
dotnet run --project src/Hub -- --plugins http://127.0.0.1:5100,http://127.0.0.1:5200
```

- `--plugins` has the address of each container, with a comma between them. Nothing else is needed for a new source of findings
- **Use only plugins you trust.** All of them get the same key, so a plugin that reaches another one could read it. Let only Vardhall reach them on the network
- `--allow-names-outside <id>` turns on a plugin that gives names of components to a service outside, or several with a comma. Without it, Vardhall asks such a plugin for nothing
- The builds come from one plugin. When several offer them, the first one in `--plugins` counts
- A finding that several plugins report is one finding, and its page says which plugins report it. A component that one of them checked is checked

## When a plugin fails

- The part of an answer that arrived is dropped. **Its last complete answer stays,** and every page says from when it is. It is kept in memory, so after a restart there is none
- While a plugin never answered, "no findings" is not known, and never zero. What the others found is shown
- A plugin with another version of the contract is not used, and the pages say so
- The page "Plugins" shows the state of each, and the age of its data. A container that never answered has only its place in `--plugins` there, because no page shows an address
- After a failure the plugins are read again after 30 seconds, otherwise after 5 minutes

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
- Findings that somebody suppressed in Dependency-Track are left out
- Without a certificate, the key and the answers are not encrypted. That is only for the same computer, or a network that nobody else reads. The settings of
  [Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel/endpoints) add a certificate
- It has an [image](Hub.md#images) too

## Write a plugin

A plugin with findings names each build by the id that the inventory gave it. The contract does not send it the list of builds yet.

A plugin with builds also takes uploads and marks. Vardhall sends an SBOM in parts of 1 MB, 100 MB at most, and asks for the end of the import until it is told. When something is
refused for good, the answer has the reason in `refusal`. When it can work a moment later, the call fails with `UNAVAILABLE`, and `vardhall upload` tries again.

In .NET, start with `PluginServer` in `src/Plugins`. It checks the key, describes the plugin, and turns a failure into an answer without details. Then add a class to
`tests/Plugins.Tests` that starts the plugin with some data and inherits `PluginContractTests`. Every plugin has to pass them, also with a source that fails or does not answer.

A field can be added to the contract at any time. A change that breaks a plugin needs a new version of it.
