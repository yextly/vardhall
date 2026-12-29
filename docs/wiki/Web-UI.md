# Web UI

The pages show which environments and bundles are affected, what is in use, and what could **not** be checked. They are the only pages people use. Dependency-Track stays behind
them, as a [plugin](Hub.md). Its settings are still made there, by administrators.

This is a first version. The pages only read, apart from accounts, keys, [exceptions](#exceptions-for-products-without-support), [decisions](#decisions-about-vulnerabilities), rules and [limits](Limits.md). The [README](../../README.md#run-the-web-pages) shows how to run it, and [Sign-in](Sign-in.md) who gets in.

## The pages

| Page | Shows |
| --- | --- |
| Overview | The first vulnerabilities to look at, the builds without an SBOM, and how much could not be checked |
| Vulnerabilities | One line for each vulnerability in each version of a component. Filters: in use, newest builds only, other builds, one or more severities, urgent, one environment, with a decision, [look again](#decisions-about-vulnerabilities), [false alarms](False-alarms.md), covered by an [exception](#exceptions-for-products-without-support), set aside by a [rule](#the-rule-for-low-risk). "By component" shows one line for each version of a component instead, with the same filters. Its link shows only the vulnerabilities of that one |
| Vulnerability | What each source says, with a link to its entry there, where it runs, whether the newest builds still have it, and what was decided |
| End of life | When the products in the builds stop getting security fixes. It starts with what has ended or ends soon. Filters: in use, newest builds only, other builds, the state, and tolerated. The page of a product has its dates, links to its maker, where it runs, and the files that contain it |
| Exceptions | Products without support that have to stay, with the reason, the person responsible and the last day |
| Rules | What the [rule for low risk](#the-rule-for-low-risk) sets aside, and who turned it on. Also what [rules of your own](#rules-of-your-own) would do |
| Limits | The [numbers](Limits.md) at which Vardhall changes what it says or allows, such as when data are old. Only administrators change them |
| Kubernetes | The APIs that charts use and that Kubernetes removes. Each [platform with a plugin](Plugins.md#a-platform-of-your-own) has such a page, and without its plugin there is no entry in the menu |
| Components | "Where is it used?" for a package, the number of a vulnerability, a container, an application or a bundle |
| Applications, Containers | Each one with its newest build and what is in use |
| Clusters | Each cluster with an SBOM, with its version of Kubernetes and the vulnerabilities of Kubernetes and the nodes |
| Bundles | What each one contains |
| Build | A summary, the result for each component, what stops getting fixes, the difference to the version most environments use, and where it is used. For a bundle, what is inside |
| Accounts, Keys, Audit log | Only for administrators. See [Sign-in](Sign-in.md) |
| Environments, Environment | What runs there, what is newer, and what was not checked |
| Plugins | Where the data comes from, whether each plugin works, and how old its data is |

A page about one thing has tabs, and each one has an address of its own. A question mark explains a word or a number. What is missing, or not known, is always in plain sight. The menu shows the version of
Vardhall.

## What the words mean

| Word | Meaning |
| --- | --- |
| Open | Found, no decision or exception counts for it, no rule sets it aside, and it is no false alarm. All the numbers of vulnerabilities are open ones |
| Covered by an exception | It is in a product without support that has to stay. It is never shown as safe |
| Set aside by a rule | [The rule for low risk](#the-rule-for-low-risk) or [one of your own](#rules-of-your-own) is on and matches it. The page and the list name the rule and its reason. It is not urgent. It never means "not affected" |
| False alarm | The maker of the component proves that this version does not have it. See [False alarms](False-alarms.md) |
| Probably a false alarm | The same proof, but it stays open, because attackers use it, the check only counts, or [the answer of a plugin is missing](False-alarms.md#what-is-never-a-false-alarm) |
| Used by attackers | A source knows of attacks with it, such as the list of known exploited vulnerabilities of CISA |
| Likelihood | How likely it is that somebody uses it in the next 30 days. This is the [EPSS](https://www.first.org/epss/) score. Without a value, nothing is shown |
| Urgent | Attackers use it, also when a source says so only under a linked number, or the likelihood is 10 % or more, or 1 % or more when it is high or critical. An administrator can [change both numbers](Limits.md). [A rule of your own](#rules-of-your-own) can mark others as urgent, and then the page names it. The urgent ones come first. One without a likelihood can be urgent too, so the filter says how many there are |
| In use | The build, or a container that ships it, has a tag `env:<name>` from `vardhall mark` |
| Newest build | The build uploaded with `--latest` |
| This SBOM can be incomplete | It has at least 50 % fewer components ([by default](Limits.md)) than the build of the same product that was uploaded before it. When the build has a version line, the one before in that line counts, if there is one. An earlier build that is short itself is left out, among the last 5. What creates the SBOM can be broken. The page of the build warns, and the upload is accepted. No warning is no proof that an SBOM is complete. Bundles never get it. It ends when the last 5 earlier builds are all short too. A build is compared only with other versions that are in the hub and were not uploaded again later, so an SBOM that replaces the one of the same version is not compared with that one |
| Not found, still there, in some | Whether the newest builds of the same products still have it. "Not known" when a source did not check one of them. In the comparison of two builds, what is gone is not known when a source did not check the new one, and what is new when it did not check the old one. None is never shown as 0 when a source did not check one of the two |
| No SBOM | A bundle lists it, but the hub has no SBOM for it. It can contain anything |
| Not checked | A policy of the recommended settings reports the component, its type has no vulnerability data, or the hub never looked at the build |
| Not identified | Nothing says which package the component is, so no source can find it |
| Not in any public source | A project of your own, the name of an operating system, or the lowest .NET runtime that an application accepts. Nobody outside can know it, so it does not count as missing |
| Ended, ends soon | The last day with security fixes has passed, or is in the next 90 days, [by default](Limits.md) |
| To fix | Ended, or ends soon |
| Tolerated | It has ended or ends soon, and an exception says why it has to stay. It is never shown as supported |
| Discontinued | It has ended, and its source publishes no last day. That can be only the opinion of the source, so the page names it |
| Extended support | Fixes that somebody has to buy or turn on. Its date is shown, but it does not change the state |
| Not known | It could not be read, or nobody looked at the build yet. **It is never shown as zero** |

- The records of a vulnerability in several sources, such as a CVE and a GHSA number, count as one. The highest severity counts
- Each version of a component counts: one CVE in two versions of a library is two vulnerabilities in the numbers
- Whether the newest build still has a vulnerability is decided by its number, not by the version of the component. "Not found" is no proof: the vulnerability can be a false alarm there, it can be suppressed
  there, or the component not checked
- When one source checked a build and another did not, its numbers are shown. The page of the build names the source that did not check it, and "Overview" and "Vulnerabilities" say that there can be more when it is in use. "Vulnerabilities" says it for the newest builds too
- Two clusters whose names differ only in upper and lower case are two products
- For a bundle, the pages count the environments that use all its containers. The hub does not know which bundle was installed

## Links to other sites

| Link | Goes to |
| --- | --- |
| The number of a vulnerability | `cve.org` for a CVE number, and the GitHub Advisory Database for a GHSA number |
| The entry of a source | The page of that number in the NVD, OSV or the GitHub Advisory Database. The other sources have no public address that is known, so a CVE number leads to `cve.org`, and anything else has no link |
| Support policy, release notes | The pages of the maker, as the [plugin](Plugins.md#the-plugin-for-support-dates) gives them |
| Guide | What the plugin of the platform names, such as the deprecation guide of Kubernetes at the release that removes the API |

- A link opens a new tab, and the other site does not learn from which page it was opened
- Vardhall never asks these sites for anything itself
- Data of others can hold any text. So only a number with a known form, and only an address with `https`, becomes a link

## Dates and times

| What | Shown |
| --- | --- |
| A moment, such as an upload, a sign-in or "data read" | As chosen with **Time** at the top right: in the time zone of the browser, or in UTC. A time in UTC says so. Hold the pointer over a time to see the other one |
| A day, such as the end of support or the last day of a decision | As a day, and never moved to another time zone. It counts in UTC |
| The day on which a key stops | It stops when that day **begins** in UTC. The form shows that moment |
| A time in a warning | As the other moments. The API gives it in UTC |

The theme is light or dark, as the system says or as chosen in the settings at the top right. The browser keeps both choices.

A turning circle says that a page waits for data, and after 3 seconds a sentence says why. With another filter, the old list stays, faded, until the new one is there.

## Exceptions for products without support

Some products have to stay although their support has ended, because of a contract or because there is no replacement. An editor or an administrator records this on the page of the release line, on the tab
"Exceptions".

- It is about a **release line**, so an update inside the line does not end it. It says why the product has to stay, who answers for it, what reduces the risk, and until when it is required
- It counts for the chosen environments, and there the entry moves from "To fix" to "Tolerated". **Other environments with the same build stay open, and so does the newest build.** Otherwise the exception for
  one customer would let the old product into the next delivery. "Everywhere" includes both, and has to be chosen on purpose
- It needs a review at least once a year, or as often as the [limit](Limits.md) of an administrator says. A review keeps it, with a sentence about what it found. Without one in time, or after the last day, everything is open again
- Nothing is changed or deleted later, so the page keeps the history. The [audit log](Sign-in.md#what-is-recorded) says who made, reviewed and ended it
- On the page of a build, a release line is "Tolerated" when every environment that runs the build has an exception. Otherwise it stays under "To fix first", with the environments where it is open. This is also true for the newest build. A note there says that it is still open for the next delivery, unless the exception is for everywhere, and the list "End of life" keeps it under "To fix"
- With "Paid extended support covers it", the last day of that support is filled in when a source knows it, and a later day gets a warning
- "No longer needed" means that nothing it counts for runs the product any more. An exception for everywhere is needed too while the newest build of a product has the release line. It is not said while something there has no SBOM, or while the data are incomplete
- It can be ended on the page of the release line, and in the list "Exceptions" also when no build has the line any more. Until then it still counts, and would tolerate the product when it comes back
- **When the support has ended, it covers the vulnerabilities of the product too, later ones included,** in the same environments. The covered ones leave the open ones and all the numbers, and the filter "Covered by an exception" shows them. While the support only ends soon, none is covered, because the maker still fixes them.
  Other components of the same build are not covered
- **What attackers use, or what has a likelihood of 10 % or more, always stays open.** The number is a [limit](Limits.md) that an administrator can change. So does everything where one of the two is not known. When no source ever gives a likelihood, for example because Dependency-Track has not loaded the EPSS scores, an exception covers no vulnerability. A vulnerability that is covered comes back by itself when one of these becomes true
- A covered vulnerability can be critical. A [decision](#decisions-about-vulnerabilities) about it still counts, and comes first
- **An exception documents a risk, and does not make it smaller or legal.** After the end of support, the maker often publishes no more vulnerabilities, so "nothing found" means little

## Decisions about vulnerabilities

An editor or an administrator decides on the page of a vulnerability. Vardhall keeps the decision in its own database, so it counts for the vulnerabilities of every plugin.

| Decision | Means | Last day |
| --- | --- | --- |
| Not affected | The vulnerability cannot be used here | If it has one |
| Risk accepted | It can be used, and somebody takes the risk for a time | Always, at most a year later, or what the [limit](Limits.md) says |

| Counts for | Later builds too |
| --- | --- |
| Only one build | No |
| All builds of an application or a container | Yes |
| Everywhere | Yes |

- It is always about one vulnerability in **one version of a component**. Another version is open again
- All the numbers of a problem count as one, such as a CVE and a GHSA number. Two CVE numbers are always two problems, so an advisory that names two of them is in the list once for each, and needs a decision for each
- An application and the container that ships it are two products. A vulnerability in both needs two decisions, or one for everywhere
- After the last day, in UTC, the vulnerability is open again
- **When attackers start to use a vulnerability, "Risk accepted" does not count any more, and it is open again.** "Not affected" still counts, but the entry is under "Look again" in the list, and "Overview" says how many there are. It leaves that list when somebody decides again, or undoes the decision
- Vardhall remembers that it saw this, so nothing that somebody decided about is closed again when a source loses its list of what attackers use. This is also true for an exception, a false alarm or a rule, and after the decision ended or was undone. Only a new decision closes it. It looks every hour, also when nobody opens a page
- A decision that is made after that replaces the older one. When the newer one ends, the vulnerability is open, and the older one does not come back. Undoing the newer one brings the older one back, as it was
- What attackers do with one CVE number says nothing about another one, also when an advisory names both. When only the advisory itself says that attackers use it, and nothing else says it for one of its CVE numbers, it counts for each of them
- The risk of a vulnerability that attackers already use can be accepted. The form says that they do, and the decision then counts until its last day
- A decision from before Vardhall kept this counts as made before attackers used the vulnerability
- **Several vulnerabilities of one version of a component can get the same decision with one reason:** open the component from the list "By component", and choose them. What attackers use, or used before, cannot be chosen, because it needs a decision of its own. When one of them cannot be decided, none is. Each one is a decision of its own afterwards, with its own line in the audit log
- Every decision needs a reason. An undone or ended one stays on the page of the vulnerability, and the [audit log](Sign-in.md#what-is-recorded) says who made and undid it
- A decision changes what is counted as open. It does not change what is inside a build, so the search, the difference between two builds and `vardhall affected` still show it
- A suppression in Dependency-Track still hides a vulnerability completely. Decide in Vardhall instead, so the reason is visible

## The rule for low risk

A rule sets vulnerabilities aside without a person looking at each one. This one is built in, and it is **off** until somebody changes it on the page "Rules". An editor can let it count. **Only an administrator can turn it on,** and change it while it is on.

| Setting | What happens |
| --- | --- |
| Off | Nothing |
| Only count | Everything stays open. The page and the filter "The rule for low risk would set aside" show it. Start with this |
| On | What it matches leaves the open ones and all the numbers. The filter "Set aside by a rule" shows it |

- It matches a vulnerability when all of this is true: the severity is low or medium, the [likelihood](#what-the-words-mean) is below 1 %, or below the [limit](Limits.md) that an administrator chose, and attackers are not known to use it
- **Set aside means "not urgent". It never means "not affected".** The rule does not know whether the code is used
- **Every source has to agree,** also under a linked number. One that says "high" keeps it open, and so does one that never answered or did not look at the build
- **It stops when a source cannot be used and its last answer is older than 7 days.** An administrator can change this [limit](Limits.md). It cannot be reached, for example, or has another version of the contract. Until then, the last answer counts. After that nothing is set aside until the source answers again, and the pages say so
- **A missing value never counts as low.** Without the EPSS scores, or without the list of known exploited vulnerabilities (KEV), nothing is set aside. The page says how many stay open because of that
- **What attackers used once is never set aside,** also when the source says later that they do not. Vardhall keeps the number of each one it sees, and looks every hour while the rule counts or is on
- It is looked at again with every reading. So a vulnerability is open again by itself on the day its severity or its likelihood rises, or attackers use it
- A decision, a false alarm and an exception come first
- What [a rule of your own](#rules-of-your-own) marks as urgent stays open
- The search, the page of a build and `vardhall affected` still show it
- The [audit log](Sign-in.md#what-is-recorded) says who changed it

## Rules of your own

An editor writes them on the page "Rules". **A new rule only counts.** It changes no list and no number, and shows what it would do. Then an administrator can turn it on. Rules can also come [from files](#rules-in-files), and then the file says whether they are on.

| Setting | What happens |
| --- | --- |
| Off | Nothing |
| Only count | The page of the rules shows what the rule would do |
| On | It sets aside or marks as urgent. The list, the page of the vulnerability and the page of the build name the rule |

- A rule does one of two things: it **sets aside** what is not urgent, or it **marks as urgent** what matters to you, however low its severity is
- It matches when every condition is true. The conditions are the severity, the [likelihood](#what-the-words-mean), the kind of component, such as `deb`, and its name, such as `linux-*`
- It counts everywhere, or only for some products. An application and the container that ships it are two products. A container has its full name, with the registry
- **Urgent always wins.** What one rule marks as urgent, no other rule sets aside, the one for low risk included. It is in the filter and the numbers of the urgent ones, and keeps its real severity and likelihood
- The page of a rule that marks as urgent says how many vulnerabilities other rules would set aside without it. Look at this number before you turn it off, delete it, or let it end
- **Only an administrator turns a rule on, and changes, turns off or deletes one that is on.** Only the [files of a directory](#rules-in-files) can do it too. When the conditions of a rule that sets aside change, it only counts again, because nobody looked at what it sets aside now. A rule that marks as urgent stays on
- A decision, a false alarm and an exception come before every rule. A rule that marks as urgent opens nothing that they closed
- "Show what it matches" says how many it is about now, before anything is saved. New vulnerabilities will match too
- **No rule sets aside what attackers use or used once, what is urgent, or what is not known.** This is not part of the rule, so nobody can turn it off. For the severity and the likelihood, the worst value of all sources decides
- When a source never answered, or cannot be used and its last answer is older than 7 days (a [limit](Limits.md)), no rule sets anything aside, and the page gives no number. It never shows 0 instead. What is marked as urgent stays urgent
- After its last day, in UTC, a rule does nothing
- When two people change the same rule, the second one is told, and sees what the first one did
- **A rule that this version does not know completely matches nothing,** and the page says so. This happens after going back to an older version. When such a rule is on, no other rule sets anything aside, because it could say that something is urgent. **Before you go back to an older version, turn off every rule that sets aside, the one for low risk first**
- Everybody who can sign in sees the rules and their reasons, so write no secrets there
- There can be 200 rules

### Rules in files

"Save all rules of your own as a file" on the page "Rules" gives a file with every rule. "Add rules from a file" adds those that are not there yet. **They only count, whatever the file says.** One mistake in the file, and nothing is added.

Vardhall can also follow a directory by itself, so the rules can be deployed as everything else. Start the hub with `--rules-directory <directory>`:

```json
{
  "format": 1,
  "rules": [
    {
      "name": "Kernel headers",
      "reason": "No kernel runs in a container",
      "mode": "Count",
      "rule": { "effect": "SetAside", "highestSeverity": "Medium", "componentTypes": ["deb"], "componentNames": ["linux-*"], "isEverywhere": true }
    }
  ]
}
```

- Vardhall reads every file there that ends with `.json`, when it starts and then every minute. It leaves out files that start with a dot, and directories below it. It adds, changes and **deletes** rules until they are the same as in the files
- It deletes a rule only when it is missing two times in a row, because files can be copied one after the other
- It finds a rule again by its name, so each name can be there only once. A new name is a new rule
- It never touches a rule that somebody wrote on the page. So when you move rules from the page into a file, delete them on the page, or they are there twice
- A rule from a file cannot be changed or deleted on the page
- **Everything or nothing.** When one file has a mistake, the directory cannot be read or has no `.json` file, all rules stay as they are, and every page with vulnerabilities says so. All files together can have 10 MB. For no rules at all, write a file with an empty list
- **The file also says whether a rule is on**, with the `mode` `On`, `Count` or `Off`. Without a `mode`, a rule only counts. So whoever can change the files can set vulnerabilities aside, without being an administrator in Vardhall, and nobody looks at the numbers before. Mount the directory read-only, and look at a new rule with `Count` first. What no rule sets aside, as above, holds here too
- The [audit log](Sign-in.md#what-is-recorded) names "Vardhall" for these changes, with the whole rule before and after
- Without `--rules-directory`, the rules from files stay, and people change them on the page. A rule whose name, reason or conditions somebody changed there belongs to the page from then on, also when the option is back. The file still adds its own rule beside it when the option is back, so change it in the file too. One that was only turned on or off still belongs to its file, and the file decides about it again
- Hubs that use the same database need the same files, or each one undoes what the other one did
- It needs a sign-in, because the rules are kept in its database
- A version without the page "Limits" refuses files with a likelihood of 10 % or more. Change them before you go back to one

| Field of `rule` | Values |
| --- | --- |
| `effect` | `SetAside` or `Urgent` |
| `highestSeverity` | Only to set aside, and required there: `Low`, `Medium`, `High` or `Critical` |
| `lowestSeverity` | Only to mark as urgent |
| `likelihoodBelowPercent` | Only to set aside, such as `0.5`. Less than 20, whatever the [limit](Limits.md) for urgent ones is. What is urgent stays open anyway |
| `likelihoodFromPercent` | Only to mark as urgent. Less than 20 |
| `componentTypes`, `componentNames` | Lists, such as `["deb"]` and `["linux-*"]` |
| `isEverywhere` | `true`, or `false` together with `products` |
| `products` | Such as `[{ "kind": "Container", "name": "registry.example/shop" }]`. The kinds are `Application`, `Container` and `Cluster` |
| `lastDay` | Such as `"2027-01-31"`, in UTC |

## End of life

- Vardhall compares the components of each build with the dates that a [plugin](Plugins.md#the-plugin-for-support-dates) gives, and with [your own](Plugins.md#your-own-support-dates).
  The plugin never learns what you use
- **No date is not the same as supported.** Most libraries have none, and the page says how many components that are. A version that its product does not list is "not known"
- Packages of a Linux distribution follow the distribution, because it fixes them until its own end, also when their first maker stopped. Only your own dates change that
- When several release lines have the same version and other dates, such as the editions of Windows, it is "not known"
- An image from a registry of your own is taken for the public product with the same name
- A component is found by its package URL. A CPE name counts only when there is none, or for a container image or a server program, because scanners guess it for libraries
- An operating system, and the shared .NET runtime, are found by their name
- The page of a product names the files that contain it, such as a program with an old library inside. A new build with the same program still has it. The files are not looked up when it is in more than 100 builds or has
  more than 5 versions
- What a cluster runs on is shown when [its SBOM](../../README.md#complete-the-sbom-of-a-kubernetes-cluster) is in the inventory
- The first time, and when the dates change, the content of every build has to be read. The page shows what is there after 10 seconds, and says how many builds are missing

## Kubernetes

The page "Kubernetes" lists the APIs that charts use and that Kubernetes removes. The page of a build shows its own.

| State | Means |
| --- | --- |
| Gone since 1.25 | The lowest release of Kubernetes that you run does not have it. The chart cannot be installed there |
| Removed in 1.36 | That release does not have it any more. Change the chart before the update |
| Deprecated | It should not be used, and no end is announced |
| Until 2028-09-30 | For a platform with days: the last day |
| May be affected | Only a part of those who use it is affected, and the SBOM cannot say who |

- The **lowest** release that you run comes from the [SBOMs of the clusters](../../README.md#complete-the-sbom-of-a-kubernetes-cluster). The newest one of each cluster counts, so it is right after every update of a cluster
- `--kubernetes-version 1.33` of the hub names it for clusters without an SBOM. When both are known, the lower one counts. A change needs a restart
- When neither is known, nothing is called gone. The same is true when the version of one cluster cannot be read, or the upload of its newest SBOM failed, because that cluster can run the lowest release. With `--kubernetes-version`, the lowest release that can be read still counts, also the one of the SBOM before a failed upload. A cluster whose very first upload failed is not noticed, so name the release for it
- The list comes from a [plugin](Plugins.md#the-plugin-for-kubernetes)
- It needs [an SBOM of each chart](../../README.md#list-the-kubernetes-apis-of-a-helm-chart), from `vardhall apis`, in the inventory. Without any, the page says that nothing was checked, and shows no numbers. When only builds outside of the chosen filter are charts, it says that no chart was found in these builds
- When no chart was found and a build could not be read, the page says that the other builds are not known yet
- It has only the APIs of Kubernetes itself. Those of other programs, such as cert-manager, are counted as "not in the list"
- `vardhall mark` finds containers and not charts. So a chart is in use only when somebody marked its build, and the page starts with all builds

## When a plugin cannot be read

- A warning says what is missing or old, without the names of plugins. Only administrators get the cause, below it and on the page "Plugins". The addresses that pipelines use name it to every key and account that may use them, because nobody sees a warning there
- [Plugins](Plugins.md#when-a-plugin-fails) says what happens to its last answer
- When the list of builds was never read, a page shows only the reason
- When the vulnerabilities were never read, or what was not checked, the rest is shown with a warning, and those figures are "not known"
- A list with a missing item is read again, up to three times, and is not used when it stays incomplete, because a short list looks like a complete one. What was not checked is read only once, because the vulnerabilities wait for it

## What is left out

| Left out | Why |
| --- | --- |
| "Fixed in" | The hub does not send it with the vulnerabilities |
| How much was checked without a vulnerability | The hub counts components for each build, and the same one is in many. Only what was not checked can be counted once |
| Names of customers, and since when something runs | The hub knows only the name of an environment. Its structure is a convention, so the pages do not split it |
| Decisions about bundles and environments | Not built yet |

## How it works

- The pages are Blazor WebAssembly, in `src/Web.Client`. A small ASP.NET Core host in `src/Hub` serves them, with a JSON API of its own
- The browser never gets a key or an address of a [plugin](Plugins.md)
- The host reads all builds, bundles and vulnerabilities at once, and the components of a build when somebody opens it. [Plugins](Plugins.md#kept-answers) says how long they are kept
- The pages load nothing from other servers, and the Content-Security-Policy forbids it. The fonts of the design are used only when they are installed
- Without a sign-in, which only a test installation can have, the host listens only on the computer it runs on, and answers only to the names of that computer. So another web
  site cannot read the pages through the browser either
