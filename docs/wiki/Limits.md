# Limits

An administrator can change these numbers on the page "Limits". A change counts at once, and the [audit log](Sign-in.md#what-is-recorded) has it. The same page has the choice [what happens when something expires](Expiry.md).

| Limit | Default | Can be | Less strict is | What it does |
| --- | --- | --- | --- | --- |
| `expiry-days` | 30 | 7 to 365 | Higher | An upload or a report of `vardhall link` [counts for so long](Expiry.md), unless somebody renews it. What has a time already keeps it. The SBOM of a [VM](Web-UI.md#vms) is old after so many days |
| `expiry-warning-days` | 7 | 1 to 30 | Lower | So many days before something ends, the pages say so |
| `support-data-age-days` | 30 | 1 to 365 | Higher | Support dates, and entries of a platform, that no source confirmed for longer get a warning |
| `support-ends-soon-days` | 90 | 1 to 730 | Lower | So many days before its last day with security fixes, the support of a product "ends soon", and it can get an [exception](Decisions.md#exceptions-for-products-without-support) |
| `short-sbom-percent` | 50 | 10 to 90 | Higher | An SBOM with so many percent fewer components than the one before [can be incomplete](Web-UI.md#what-the-words-mean) |
| `fixes-age-days` | 7 | 1 to 30 | Higher | Fixes that a maker did not confirm for longer prove no [false alarm](False-alarms.md) any more |
| `rule-source-age-days` | 7 | 1 to 30 | Higher | When a source of vulnerabilities cannot be used, its last answer counts for so long. After that, no rule sets anything aside, and no false alarm leaves the list |
| `urgent-likelihood-percent` | 10 | 0.1 to 20 | Higher | A vulnerability that is at least so likely is [urgent](Web-UI.md#what-the-words-mean). No rule and no exception hides it |
| `urgent-likelihood-severe-percent` | 1 | 0.1 to 10 | Higher | The same when it is high or critical. An exception can still cover it |
| `low-risk-likelihood-percent` | 1 | 0.1 to 10 | Higher | The [rule for low risk](Rules.md#the-rule-for-low-risk) sets aside only what is less likely |
| `accepted-risk-months` | 12 | 1 to 24 | Higher | The last day of an [accepted risk](Decisions.md#decisions-about-vulnerabilities) is at most so many months away |
| `exception-review-months` | 12 | 1 to 24 | Higher | The next review of an [exception](Decisions.md#exceptions-for-products-without-support) is at most so many months away |
| `key-months` | 12 | 1 to 12 | Never | A new [key](Sign-in.md#keys) ends after so many months at most. It can only be shorter than the default |

**Less strict** means that Vardhall warns later, hides more or allows more than with the default. The page marks such a value for every reader.

- **No rule and no exception hides what attackers use,** or what has no known likelihood, whatever the numbers are
- **A higher `fixes-age-days` or `rule-source-age-days` trusts old answers for longer.** An old answer does not know when a maker took a fix back, or when attackers began to use something
- With 1 day for `fixes-age-days`, false alarms can be open again for a short time each day
- The two other likelihoods cannot be higher than `urgent-likelihood-percent`, and `expiry-warning-days` has to be lower than `expiry-days`
- A change of the last three counts only for what is new. Decisions, exceptions and keys that are there keep their day
- A key for "Reading" can read them at `/api/limits`. No key can change them

How long the audit log is kept is an [option of the hub](Install.md#options-of-the-hub).
