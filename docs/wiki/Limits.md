# Limits

At some numbers Vardhall changes what it says or allows, such as the age at which data are called old. The page "Limits" shows them all, with who changed them last, and administrators change them there. A change
counts at once, for everybody and without a restart. Until somebody changes one, the defaults count.

| Limit | Default | Can be | Less strict is | What it does |
| --- | --- | --- | --- | --- |
| `environment-age-days` | 30 | 1 to 365 | Higher | After so many days without a new file for `vardhall mark`, the pages warn that [something else can run](Environment-SBOMs.md#how-it-is-used) in an environment |
| `support-data-age-days` | 30 | 1 to 365 | Higher | Support dates, and entries of a platform, that no source confirmed for longer get a warning |
| `support-ends-soon-days` | 90 | 1 to 730 | Lower | So many days before its last day with security fixes, the support of a product "ends soon", and it can get an [exception](Web-UI.md#exceptions-for-products-without-support) |
| `short-sbom-percent` | 50 | 10 to 90 | Higher | An SBOM with so many percent fewer components than the one before [can be incomplete](Web-UI.md#what-the-words-mean) |
| `fixes-age-days` | 7 | 1 to 30 | Higher | Fixes that a maker did not confirm for longer prove no [false alarm](False-alarms.md) any more |
| `rule-source-age-days` | 7 | 1 to 30 | Higher | When a source of vulnerabilities cannot be used, its last answer counts for so long. After that, no rule sets anything aside, and no false alarm leaves the list |
| `urgent-likelihood-percent` | 10 | 0.1 to 20 | Higher | A vulnerability that is at least so likely is [urgent](Web-UI.md#what-the-words-mean). No rule and no exception hides it |
| `urgent-likelihood-severe-percent` | 1 | 0.1 to 10 | Higher | The same when it is high or critical. An exception can still cover it |
| `low-risk-likelihood-percent` | 1 | 0.1 to 10 | Higher | The [rule for low risk](Web-UI.md#the-rule-for-low-risk) sets aside only what is less likely |
| `accepted-risk-months` | 12 | 1 to 24 | Higher | The last day of an [accepted risk](Web-UI.md#decisions-about-vulnerabilities) is at most so many months away |
| `exception-review-months` | 12 | 1 to 24 | Higher | The next review of an [exception](Web-UI.md#exceptions-for-products-without-support) is at most so many months away |
| `key-months` | 12 | 1 to 12 | Never | A new [key](Sign-in.md#keys) ends after so many months at most. It can only be shorter than the default |

- **What a source says attackers use always stays open,** whatever the numbers are. No rule and no exception hides what has no known likelihood either
- **A higher `fixes-age-days` or `rule-source-age-days` trusts old answers for longer.** An old answer does not know when a maker took a fix back, or when attackers began to use something. While a source is silent, such a vulnerability can be out of the list for as long as the limit says
- With 1 day for `fixes-age-days`, false alarms can be open again for a short time each day, because the plugin for fixed versions asks the makers once a day
- The two other likelihoods cannot be higher than `urgent-likelihood-percent`. The hub refuses a change after which they would be. When they are stored like that in some other way, all three have their defaults
- When `urgent-likelihood-percent` gets lower than what a [rule of your own](Web-UI.md#rules-of-your-own) asks for, the rule stays as it is, and what is urgent stays open anyway. Only a change of the rule has to fit
- **Less strict** means that Vardhall warns later, hides more or allows more than with the default. The page marks each such value for every reader
- A change of the last three counts only for what is new. Decisions, exceptions and keys that are there keep their day
- The days, the months and the percentage of components are whole numbers. The likelihoods can have two decimals. The hub refuses everything else, and then changes none of the limits of the same change
- When somebody else changed a limit since the page was read, the change is refused, and the page shows the limits as they are now
- The [audit log](Sign-in.md#what-is-recorded) has an entry for each changed limit, with the value before and after. The log of the hub names the limits that are not the default when it starts
- A page that was open during a change can name the old number until it is loaded again
- No key can change a limit. A key for reading can read them at `/api/limits`
- Without the sign-in, the defaults count, and nobody can change them
- When a later version does not accept a stored value any more, its default counts, and the page and the log say so

These have a setting of their own: how long the [audit log](Sign-in.md#what-is-recorded) is kept, how old a file for [`vardhall mark`](Environment-SBOMs.md) can be, and when Dependency-Track
[deletes obsolete entries](Hub.md).
