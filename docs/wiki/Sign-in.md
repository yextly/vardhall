# Sign-in

Vardhall shows the weak points of every environment, so nobody reads anything without an account or a key.

## Roles

| Role | May |
| --- | --- |
| Viewer | Read everything |
| Editor | Also [decide about vulnerabilities, make exceptions](Decisions.md), and write [rules](Rules.md) that only count |
| Administrator | Also turn rules on, change the [limits](Limits.md), manage accounts and keys, and read the audit log |

Each address that reads or changes data asks for a claim, and never for a role. A role is a fixed set of claims, and an address that names nothing is refused. Everybody reaches the sign-in, personal links, the health checks and the files of the pages. The values of the limits need any of the first five claims. The pages show only what the claims of a person open.

| Claim | Opens | Viewer | Editor | Administrator |
| --- | --- | --- | --- | --- |
| `risks.read` | Overview, vulnerabilities, end of life, platforms, exceptions, expiry | Yes | Yes | Yes |
| `inventory.read` | Search, applications, containers, bundles, clusters, VMs, environments, builds | Yes | Yes | Yes |
| `rules.read` | The rules and the checks for false alarms | Yes | Yes | Yes |
| `limits.read` | The page "Limits". The values are in the texts of all pages, so every reader gets them | Yes | Yes | Yes |
| `plugins.read` | The plugins and their state | Yes | Yes | Yes |
| `decisions.write` | Decide about vulnerabilities | | Yes | Yes |
| `exceptions.write` | Make, review and end exceptions | | Yes | Yes |
| `rules.write` | Write rules that only count | | Yes | Yes |
| `rules.activate` | Turn rules on, and change those that are on | | | Yes |
| `limits.write` | Change the limits | | | Yes |
| `expiry.write` | Choose what happens when a build [expires](Expiry.md). The choice is on the page "Limits", so it also needs `limits.read` and `risks.read` | | | Yes |
| `plugins.details` | See the cause of a problem | | | Yes |
| `accounts.manage` | Accounts, their roles and personal links | | | Yes |
| `keys.manage` | Create and revoke keys | | | Yes |
| `audit.read` | Read the audit log | | | Yes |

The table is in `src/Hub/SignIn/Access.cs`. The hub looks up the role for every request, so another role counts at once.

**Everybody who can sign in sees all environments.** There are no limits for single ones yet.

## Accounts

1. An administrator adds the account, and gets a personal link. It works once, and for 24 hours
2. The person opens it, chooses a password, and scans the QR code with an authenticator app
3. After that, the person signs in with user name, password and code

- **Lost password or phone:** the administrator makes a new personal link. The old password and the open sessions end at once
- **No administrator can sign in:** run [`recover`](Install.md#options-of-the-hub) where the hub runs. It prints a link that works for 15 minutes. Run it by hand, so the link does not stay in the log of a job
- Five wrong attempts lock an account for five minutes, and longer when the password was right. A personal link opens it
- A session ends after eight hours. An account that nobody used for 90 days is blocked
- The last administrator cannot be blocked, or get another role

## Test mode

With `--test-mode true`, a password is enough and nobody needs an authenticator app. **Never use it for real data.**

An account that already has an authenticator app still needs its code. When the mode is turned off, everybody without an app has to add one at the next sign-in. **Set the installation up again before it holds real data,** because
somebody who knows a password from the test could add an app first.

## Limits

They count for signing in, for opening a personal link and for setting up an account:

| Limit | Value |
| --- | --- |
| Attempts from one client | 30 in a minute. After that the answer is 429, and nothing is recorded |
| Attempts from all IPv6 networks with the same first 48 bits | 120 in a minute, because one customer can have thousands of them |
| Attempts at the same time, from everybody | 8. The next 200 wait for their turn, without a connection to the database |
| Size of a request | 16 KB |

A client is one IPv4 address, or one IPv6 network of 64 bits. **Behind a proxy, [name its network](Install.md#before-others-can-reach-it).** Otherwise everybody counts as one client.

## Keys

Pipelines and scripts use keys. An administrator makes them on the page "Keys":

| For | May | Claims |
| --- | --- | --- |
| Uploading SBOMs | Run `vardhall upload` | `sboms.upload` |
| Reporting what runs | Run `vardhall link`, `vardhall unlink` and `vardhall renew` | `links.write` |
| Retiring what is obsolete | Run `vardhall retire` | `builds.retire` |
| Reading | Read what the pages show, and run `vardhall ls` and `vardhall affected` | The five that a viewer has |

- Each opens only its own line. No key can manage accounts, keys or limits
- The commands take it from `VARDHALL_HUB_KEY`. Other programs send it in the header `Authorization: Bearer <key>`
- It is shown once, ends after a year at most ([by default](Limits.md)), and can be revoked

## What is recorded

The audit log has every sign-in, also refused ones, every change of an account, key, decision, exception, rule or limit, every accepted SBOM, every `vardhall link` or `unlink` that changed something, every build that `vardhall renew` brought back, everything that was [retired](Commands.md#retire) or became inactive, and every change of the [expiry](Expiry.md). It is kept for 90 days, or as `--audit-days` says.

A refused sign-in is recorded with the address that it came from, which is personal data. A user name that does not exist is not recorded, because people type passwords there by mistake.

## What is stored

- Passwords, sessions, personal links and keys are stored only as hashes. Passwords use PBKDF2-HMAC-SHA512 with 220,000 rounds
- **The key of an authenticator app is stored as it is,** because a code can only be checked with it. So protect the database and its backups

## Add another way to sign in

A provider is one class with `ISignInProvider` in `src/Hub/SignIn`, registered in `SignInSetup`. `InventedProvider` in the tests is an example.

- It only says who somebody is. Vardhall decides with the role what this person may do
- It finds an account by its own name and the permanent id of the person, never by a name or an email address. So `Name` can never change
- It has to ask for a second factor itself, and then calls `SessionService.StartAsync`
- It never creates an account. An administrator does. The page to connect an account with another provider is not built yet
- `--sign-in local,<name>` turns it on
