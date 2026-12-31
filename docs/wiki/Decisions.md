# Decisions and exceptions

An editor or an administrator can say that a vulnerability does not matter, or that a product without support has to stay. Every decision and exception needs a reason, and none is deleted later, so the pages keep the history. The
[audit log](Sign-in.md#what-is-recorded) has them too, but only for as long as it is kept.

Neither changes what is inside a build. So the search, the difference between two builds and `vardhall affected` still show everything.

## Decisions about vulnerabilities

On the page of a vulnerability:

| Decision | Means | Last day |
| --- | --- | --- |
| Not affected | The vulnerability cannot be used here | If it has one |
| Risk accepted | It can be used, and somebody takes the risk for a time | Always, at most a year later ([by default](Limits.md)) |

It counts for only one build, for all builds of an application or a container, or everywhere. Only the last two include later builds.

- It is about one vulnerability in **one version of a component.** Another version is open again
- A CVE and a GHSA number of the same problem count as one. Two CVE numbers always need two decisions
- An application and the container that ships it are two products. A vulnerability in both needs two decisions, or one for everywhere
- After the last day, in UTC, the vulnerability is open again
- **When attackers start to use it, an accepted risk ends and it is open again.** "Not affected" still counts, but is listed under "Look again" until somebody decides again. Vardhall looks every hour, and remembers it
- The risk of what attackers already use can be accepted too. The form says so, and the decision then counts until its last day
- Undoing a decision brings the one before it back. When a decision ends by its date, the one before does not come back
- To decide about several vulnerabilities of one version of a component at once, open it from the list "By component". What attackers use, or used before, needs a decision of its own
- **Do not suppress a vulnerability in Dependency-Track.** That hides it completely, without a reason

## Exceptions for products without support

Some products have to stay after their support has ended, because of a contract or without a replacement. Record it on the page of the release line, on the tab "Exceptions".

- It says why the product has to stay, who answers for it, what reduces the risk, and until when it is needed
- It is about a **release line,** so an update inside the line does not end it
- It counts for the chosen environments. **Other environments and the newest build stay open,** so the old product does not get into the next delivery unnoticed. "Everywhere" includes both
- **An exception for an environment also covers its VMs, and the containers, applications and bundles on them.** But only when the VM is in no other environment, or the exceptions together cover all of them. Otherwise the VM, and what runs on it, stays open in each of them
  - What also runs somewhere without the VM stays open there
  - For a VM that is a node of a cluster, choose the cluster too, as for everything on a cluster
  - No exception for an environment covers a VM that is in none. Choose "Everywhere", or the VM itself when the form shows it
  - When the VM comes to another environment, the exception does not count for it any more
- It needs a review at least once a year ([by default](Limits.md)). Without one in time, or after the last day, everything is open again
- "Does not count now" means that what it names runs the product, but a VM is also in an environment without an exception. Make one for that environment too, or end this one
- "No longer needed" means that nothing it counts for runs the product any more. End it then, or it counts again when the product comes back

**After the end of support, it covers the vulnerabilities of the product too,** later and critical ones included. They leave the open list, and the filter "Covered by an exception" shows them.

- What attackers use, or what has a [likelihood](Web-UI.md#what-the-words-mean) of 10 % or more ([by default](Limits.md)), stays open. So does everything where one of the two is not known
- Other components of the same build are not covered
- **An exception documents a risk, and does not make it smaller or legal.** After the end of support, the maker often publishes no more vulnerabilities, so "nothing found" means little
