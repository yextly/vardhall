# Web UI

The pages show which environments and bundles are affected, what is in use, and what could **not** be checked. They are the only pages people use. Dependency-Track stays behind
them, as a [plugin](Hub.md). Until the pages can do it, decisions about findings and its settings are still made there, by administrators.

This is a first version. Apart from accounts and keys, the pages only read. The [README](../../README.md#run-the-web-pages) shows how to run it, and [Sign-in](Sign-in.md) who gets in.

## The pages

| Page | Shows |
| --- | --- |
| Overview | The findings in the most environments, the builds without an SBOM, and how much could not be checked |
| Findings | One line for each vulnerability in each version of a component. Filters: in use, newest builds only, other builds, high and critical, one environment |
| Finding | How it reaches the environments, what each source says, and whether the newest builds still have it |
| Components | "Where is it used?" for a package, the number of a vulnerability, a container, an application or a bundle |
| Products | Every application and container with its newest build and what is in use, and the bundles |
| Build | The content of a bundle, a container or an application, the result for each component, and the difference to the version most environments use |
| Accounts, Keys, Audit log | Only for administrators. See [Sign-in](Sign-in.md) |
| Environments, Environment | What runs there, what is newer, and which applications have no SBOM |
| Plugins | Where the data comes from, whether each plugin works, and how old its data is |

## What the words mean

| Word | Meaning |
| --- | --- |
| In use | The build, or a container that ships it, has a tag `env:<name>` from `vardhall mark` |
| Newest build | The build uploaded with `--latest` |
| No SBOM | A bundle lists it, but the hub has no SBOM for it. It can contain anything |
| Not checked | A policy of the recommended settings reports the component, its type has no vulnerability data, or the hub never looked at the build |
| Not identified | Nothing says which package the component is, so no source can find it |
| Not known | It could not be read, or nobody looked at the build yet. **It is never shown as zero** |

- The records of a vulnerability in several sources, such as a CVE and a GHSA number, are one finding. The highest severity counts
- Whether the newest build still has a finding is decided by the vulnerability, not by the version of the component. "Not found" is no proof: the finding can be suppressed
  there, or the component not checked
- For a bundle, the pages count the environments that use all its containers. The hub does not know which bundle was installed

## When a plugin cannot be read

- Its last complete answer stays, with a warning that says from when it is. [Plugins](Plugins.md#when-a-plugin-fails) has the details
- When the list of builds was never read, a page shows only the reason
- When the findings were never read, or what was not checked, the rest is shown with a warning, and those figures are "not known"
- A list that changed while it was read is not used, because a short list looks like a complete one. A reading with a problem is repeated after 30 seconds

## What is left out

| Left out | Why |
| --- | --- |
| End of support, removed APIs, servers and platforms | The hub has no such data yet |
| Vulnerabilities used in attacks | The recommended settings load no source for it. A "no" would look like an answer |
| "Fixed in" | The hub does not send it with the findings |
| How much was checked without a finding | The hub counts components for each build, and the same one is in many. Only what was not checked can be counted once |
| Names of customers, and since when something runs | The hub knows only the name of an environment. Its structure is a convention, so the pages do not split it |
| Containers in use without an SBOM | They have no entry that could get a tag. Only `vardhall mark` lists them |
| Decisions, rules, sources | Not built yet |

## How it works

- The pages are Blazor WebAssembly, in `src/Web.Client`. A small ASP.NET Core host in `src/Hub` serves them, with a JSON API of its own
- Only the host talks to the [plugins](Plugins.md), and only a plugin talks to its source. The browser never gets a key or an address
- The host reads all builds, bundles and findings at once, and keeps them for 5 minutes. Requests at the same time wait for one reading. The components of a build are read
  when somebody opens it
- The pages load nothing from other servers, and the Content-Security-Policy forbids it. The fonts of the design are used only when they are installed
- Without a sign-in, which only a test installation can have, the host listens only on the computer it runs on, and answers only to the names of that computer. So another web
  site cannot read the pages through the browser either
