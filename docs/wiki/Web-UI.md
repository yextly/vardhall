# Web UI

The pages show what is affected, what is in use, and what could **not** be checked. [Install](Install.md) says how to run them, and [Sign-in](Sign-in.md) who gets in.

## The pages

At the top, there are two areas. "Daily work" says what to look at now. "Administration" is for what nobody needs every day, and its bar has another color. [Who sees which page](Sign-in.md) depends on the role.

### Daily work

| Page | Shows |
| --- | --- |
| Overview | How much is urgent, what could not be checked, what to look at first, and how many products lose their support |
| Search | Where a package, a vulnerability, a container, an application, a VM or a bundle is used |
| Vulnerabilities | One line for each vulnerability in each version of a component. Filters choose what is in use, urgent, in one environment, or set aside. "By component" groups them |
| Vulnerability | What each source says, where it runs, whether the newest builds still have it, and what was decided |
| End of life | Products in the builds that get no more security fixes, now or soon |
| Exceptions | [Products without support](Decisions.md#exceptions-for-products-without-support) that have to stay |
| Expiry | What [ends soon](Expiry.md) or is over, because nobody uploaded, reported or renewed it |
| Kubernetes | [APIs](#kubernetes) that charts use and that Kubernetes removes. Each [platform with a plugin](Plugins.md#a-platform-of-your-own) has such a page |
| Applications, Containers, Bundles, Clusters | Each one with its newest build and what is in use |
| VMs | The [servers](#vms), virtual or physical, with their operating system and the age of their SBOM |
| Environments | What runs there, what is newer, and what was not checked |

### Administration

| Page | Shows |
| --- | --- |
| Summary | The state of the pages below |
| Rules | [Rules](Rules.md) that set vulnerabilities aside or mark them as urgent, and what the checks for [false alarms](False-alarms.md) found |
| Limits | [Numbers](Limits.md) that an administrator can change, and what happens when something [expires](Expiry.md) |
| Plugins | Whether each source of data works, how old its data is, and for administrators [why it fails](Plugins.md#when-a-plugin-fails) |
| Accounts, Keys, Audit log | Only for administrators |

A question mark on a page explains a word or a number. At the top right, choose the theme, and whether times are local or in UTC. The last day of a support or a decision counts in UTC.

## What the words mean

| Word | Meaning |
| --- | --- |
| CVE, GHSA | Public numbers of vulnerabilities. GHSA numbers come from GitHub, and one problem can have both |
| Open | Found, and no decision, exception, rule or false alarm takes it out. The numbers of vulnerabilities are open ones |
| Urgent | Attackers use it, or its likelihood is 10 % or more, or 1 % or more when it is high or critical ([by default](Limits.md)). A [rule](Rules.md) can mark others |
| Used by attackers | A source knows of attacks, such as the list of known exploited vulnerabilities of CISA |
| Likelihood | How likely it is that somebody uses it in the next 30 days: the [EPSS](https://www.first.org/epss/) score |
| Covered by an exception | It is in a product without support that has to stay. It is not safe |
| Set aside by a rule | Not urgent, because of a [rule](Rules.md). It can still affect you |
| False alarm | The maker [proves](False-alarms.md) that this version does not have it |
| Probably a false alarm | The same proof, but it [stays open](False-alarms.md#what-always-stays-open), or the check only counts |
| In use | [`vardhall link`](Commands.md#link) named the build, or something that contains it, for an environment. A [VM](#vms) that sends its packages is in use without that, and so is what was reported on it |
| VM | A server, virtual or physical. "(VM)" after a name says that it is the server, and not an application with that name |
| Old SBOM | The SBOM of the VM was made, or last imported, more than 30 days ago ([by default](Limits.md)), so what was installed or updated since then is not checked |
| Ends soon, over | Nobody repeated the upload or the report in [time](Expiry.md) |
| Newest build | The build uploaded with `--latest` |
| No SBOM | Vardhall knows of the build, but has no SBOM. It can contain anything |
| Not checked | No source could look at the component or the build |
| Not identified | Nothing says which package the component is, so nothing can be found |
| Not in any public source | Nobody outside can know it, such as a project of your own |
| This SBOM can be incomplete | It has at least 50 % fewer components ([by default](Limits.md)) than an earlier build. Look at what creates it. No warning is no proof that an SBOM is complete |
| To fix | Its support has ended, or ends in the next 90 days ([by default](Limits.md)) |
| Tolerated | The same, but an exception says why it has to stay. It is not supported |
| Discontinued | It has ended, and its source publishes no last day |
| Extended support | Fixes that somebody has to buy or turn on. It does not change the state |
| Not known | It could not be read, or nobody looked yet. **It is never shown as zero** |

- A CVE and a GHSA number of the same problem count as one, with the highest severity. The same CVE in two versions of a library counts as two
- "Not found" in the newest build is no proof: it can be suppressed or not checked there
- The search shows up to 5,000 entries, and each component in each build is one: 200 servers with 25 matching packages each reach that. With more, only those with exactly the typed name are shown, and with more than
  10,000 none. Then type more of the name, or the start of a package URL, such as `pkg:deb/ubuntu/openssl`
- For a bundle, the pages count the environments that it is linked to, and those that use **all** its containers

## VMs

- The list and the page of a VM show its operating system, until when that gets security fixes, and from when the SBOM is. The page also has its packages, what runs on it, and where it is
- **A VM without an SBOM is "Not checked",** and one with an old SBOM has the sign "Old". An operating system without a version, or one that the [support dates](Plugins.md#the-plugin-for-support-dates) do not name, is "Not known"
- The page of an environment has the tab "VMs" when it has some. Those of its cluster are there too
- A vulnerability in a package of a VM names the VM. One in a container names the container, and [`vardhall ls --holders`](Commands.md#ls) says on which VM that runs
- In the numbers of environments, a VM that is in an environment does not count apart. One in no environment, on which something runs, is in the list of the environments, with a note
- **A VM that sent its SBOM is "In use", also when nobody [linked](Commands.md#link) it.** It is shown with "No known environment". In the numbers of environments it counts only when something was reported on it. When its [time](Expiry.md) is over, or somebody retired it, it is not in use by itself any more
- An [exception](Decisions.md#exceptions-for-products-without-support) for an environment also covers its VMs and what runs on them, when it covers every environment that has the VM

## End of life

- The dates come from a [plugin](Plugins.md#the-plugin-for-support-dates), and from [your own file](Plugins.md#your-own-support-dates)
- **No date is not the same as supported.** Most libraries have none, and the page says how many
- Packages of a Linux distribution follow the distribution
- An image from a registry of your own is taken for the public product with the same name
- The page of a product names the files that contain it, except when it is in very many builds
- After a start, or when the dates change, all builds have to be read. Until then, the page says how many are missing

## Kubernetes

| State | Means |
| --- | --- |
| Retired in 1.25 | The oldest release that you run does not have the API. Installing or updating the chart fails there. What already runs usually keeps running |
| Retires in 1.36 | The oldest release that you run still has the API. Change the chart before the update to 1.36. When no release is known, the API can be retired already |
| No retirement date | The API is deprecated: do not use it for anything new. No release is known that retires it |
| Retires after 2028-09-30 | For a platform with days: the last day |
| May be affected | Only a part of the users is, and the SBOM cannot say who |

It needs three things:

- **An SBOM of each chart,** from [`vardhall apis`](Commands.md#apis). A chart is in use only when [`vardhall link`](Commands.md#link) named it, so the page starts with all builds
- **The oldest release that you run,** from the [SBOMs of the clusters](Commands.md#a-kubernetes-cluster) or `--kubernetes-version`. The older one counts. Without the option, nothing is called retired when no release is known, or when one cluster cannot be read
- **The [plugin for Kubernetes](Plugins.md#the-plugin-for-kubernetes).** It knows only the APIs of Kubernetes itself. Others, such as those of cert-manager, are "not in the list"

A cluster whose very first upload failed is not noticed. Name its release with `--kubernetes-version`.

## When data is missing

A warning says what is missing or old. The last good answer of a [plugin](Plugins.md#when-a-plugin-fails) stays, and each page shows from when its data is. Administrators see the cause on the page "Plugins".
