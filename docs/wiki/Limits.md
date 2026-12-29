# Limits

At some numbers Vardhall changes what it says, such as the age at which data are called old. The page "Limits" shows them all, with who changed them last, and administrators change them there. A change
counts at once, for everybody and without a restart. Until somebody changes one, the defaults count.

| Limit | Default | Can be | Less strict is | What it does |
| --- | --- | --- | --- | --- |
| `environment-age-days` | 30 | 1 to 365 | Higher | After so many days without a new file for `vardhall mark`, the pages warn that [something else can run](Environment-SBOMs.md#how-it-is-used) in an environment |
| `support-data-age-days` | 30 | 1 to 365 | Higher | Support dates, and entries of a platform, that no source confirmed for longer get a warning |
| `support-ends-soon-days` | 90 | 1 to 730 | Lower | So many days before its last day with security fixes, the support of a product "ends soon", and it can get an [exception](Web-UI.md#exceptions-for-products-without-support) |
| `short-sbom-percent` | 50 | 10 to 90 | Higher | An SBOM with so many percent fewer components than the one before [can be incomplete](Web-UI.md#what-the-words-mean) |

- **Less strict** means that Vardhall warns later than with the default. The page marks each such value for every reader
- All of them are whole numbers. The hub refuses everything else, and then changes none of the limits of the same change
- When somebody else changed a limit since the page was read, the change is refused, and the page shows the limits as they are now
- The [audit log](Sign-in.md#what-is-recorded) has an entry for each changed limit, with the value before and after. The log of the hub names the limits that are not the default when it starts
- A page that was open during a change can name the old number until it is loaded again
- No key can change a limit. A key for reading can read them at `/api/limits`
- Without the sign-in, the defaults count, and nobody can change them
- When a later version does not accept a stored value any more, its default counts, and the page and the log say so

These have a setting of their own: how long the [audit log](Sign-in.md#what-is-recorded) is kept, how old a file for [`vardhall mark`](Environment-SBOMs.md) can be, and when Dependency-Track
[deletes obsolete entries](Hub.md).
