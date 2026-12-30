# Sign-in

Vardhall shows the weak points of every environment, so nobody reads anything without an account or a key.

## Decisions

- **How a person proves who they are is a provider.** The first one is `local`: accounts with a password and the code of an authenticator app
- **A provider only says who somebody is.** What this person may do is decided by Vardhall, with the role of the account
- **An account is found only by its link:** the name of the provider and the permanent id of the person there. Never by a name or an email address, because those can go to
  somebody else
- **No account is ever created by signing in.** An administrator creates it, and only for staff
- **Pipelines use keys.** A key stands for no person, so it is no provider
- **A password alone opens nothing,** unless the whole installation is in [test mode](#test-mode)

## Roles

| Role | May |
| --- | --- |
| Viewer | Read everything |
| Editor | Also [decide about vulnerabilities](Web-UI.md#decisions-about-vulnerabilities), make [exceptions for products without support](Web-UI.md#exceptions-for-products-without-support), let the [rule for low risk](Web-UI.md#the-rule-for-low-risk) count, and write [rules of their own](Web-UI.md#rules-of-your-own) that only count |
| Administrator | Also turn the [rule for low risk](Web-UI.md#the-rule-for-low-risk) and the [rules of your own](Web-UI.md#rules-of-your-own) on, change them while they are on, change the [limits](Limits.md), manage accounts and keys, and read the audit log |

There are no limits for single environments yet. **Everybody who can sign in sees all of them.**

## Accounts

1. An administrator adds the account, and gets a personal link
2. The person opens the link, chooses a password, and scans the QR code with an authenticator app. The link works once, and for 24 hours
3. After that, the person signs in with user name, password and code

- A lost password or authenticator app needs a new personal link. It ends the old password and the open sessions at once, and only the newest link works
- An administrator can make a link for the own account, for example for a new phone. The own sessions stay until the link is used, so copy it before you leave the page. When it is
  lost, `recover` helps
- Five wrong attempts lock an account for five minutes. When the password was right and a code was wrong, each lock is twice as long as the one before, up to five hours and
  twenty minutes, until the person gets in. A personal link opens a locked account too, and setting it up again ends the lock
- Every refusal gives the same answer, so nobody learns which accounts exist
- A code has six digits and works once. After a newer code was used, the ones before it do not work any more
- There is no master password. When no administrator can sign in, whoever has access to the container runs `recover`, also while the account is locked. It removes the password and
  ends the sessions of the account at once. Only the link that it prints opens the account. When that is too old, run it again
- A session ends after eight hours. Blocking an account ends its sessions at the next request
- An account that nobody used for 90 days is blocked. The administrator who signed in last never is
- The last administrator cannot be blocked, or get another role

## Test mode

`--test-mode true` is for an installation that is made only for tests, and often made again. Nobody has to add it to an authenticator app.

- **It is for the whole installation.** Every account without an authenticator app needs only its password, and new accounts are not asked to add one
- An account that already has an authenticator app still needs its code, until a personal link sets it up again
- Everything else stays, such as long passwords, the lock after five wrong ones, and the audit log
- **Never use it for real data.** A password is then all that protects it. The log has a warning at every start
- After it is turned off, the sessions of everybody without an authenticator app end. The next sign-in asks for a new password and an authenticator app
- **Set it up again before it holds real data.** Whoever knows a password from the test could add an authenticator app first, and accounts and keys from the test stay

## Limits

They apply to signing in, to opening a personal link and to setting up an account. Whoever is signed in is never stopped by them.

| Limit | Value |
| --- | --- |
| Attempts from one client | 30 in a minute. After that the answer is 429, and nothing is recorded |
| Attempts from all IPv6 networks with the same first 48 bits | 120 in a minute, because one customer can have thousands of them |
| Attempts at the same time, from everybody | 8. The next 200 wait for their turn, without a connection to the database |
| Size of a request | 16 KB |

- A client is one IPv4 address, or one IPv6 network of 64 bits. People behind the same router count as one
- **Behind a proxy, name its network with `--proxy-network 192.0.2.0/24`.** Without it, everybody behind the proxy counts as one client, so one of them can use up the attempts of
  all. The log has a warning then
- The proxy has to add the address it sees to `X-Forwarded-For`, or replace the header with it. If it passes on what a client wrote there, everybody can choose an address. If it
  sends no such header, everybody behind it is one client
- The hub believes the header `X-Forwarded-For` only from that network. So it must contain nothing but proxies, and must be as small as possible. Several networks are separated
  by commas
- The limits are counted by each running hub, and start again when it starts

## Before others can reach it

- **HTTPS in front of the hub.** Let the proxy refuse plain HTTP or redirect it, and send `Strict-Transport-Security`. The hub does not send it
- Name the network of the proxy with `--proxy-network`, and the names it answers to with `--AllowedHosts`
- **Encrypt the way to the database** with `SSL Mode=VerifyFull` in `VARDHALL_DATABASE`, unless both are in the same private network. The default of the driver uses encryption only
  when the server offers it
- Set `Maximum Pool Size` there too, below what the database server allows, for example 50. The driver opens up to 100 connections, which is all that PostgreSQL allows by default
- Let the proxy limit the requests of each client. The limits above are only for signing in
- Sign in for the first time right after `setup`, delete the file with the password, and make a second administrator
- Run `recover` by hand. It prints a link that opens the account, so its output must not stay in the log of a job

## Is it running?

| Address | Says | For |
| --- | --- | --- |
| `/alive` | The hub answers. It does not ask the database | Deciding whether to restart it |
| `/health` | The hub reaches its database | Deciding whether to send requests to it |

A restart does not help when the database is down, so never use `/health` for that. With `--AllowedHosts`, both need one of these names in the header `Host`.

## Keys

| For | May |
| --- | --- |
| Uploading SBOMs | Send SBOMs with `vardhall upload`, and ask whether they were imported |
| Marking builds in use | Run `vardhall mark`. Its answer names the builds that change |
| Reading | Read what the pages show, and run `vardhall affected` and `vardhall ls` |

Each opens only its own line. The commands take the key from `VARDHALL_HUB_KEY`. Other programs send it in the header `Authorization: Bearer <key>`.

A key is shown once, ends after a year at most, or earlier when an administrator chose a shorter [limit](Limits.md), and can be revoked. No key can manage accounts or keys.

## What is recorded

Sign-ins, refused ones included, every change of an account or key, every decision about a vulnerability, every exception, every change of a rule or a [limit](Limits.md), and what keys did, for 90 days by default:

- Each SBOM that was accepted, with the build
- Each rule that somebody, or a [file](Web-UI.md#rules-in-files), wrote, changed, turned on or off, or deleted, with the whole rule before and after
- Each `vardhall mark` that had something to change, with the environments and the number of builds. The builds themselves are in its answer

The name that somebody typed is recorded only when there is such an account, because people type passwords into that field by mistake.

A refused sign-in is recorded with the address that it came from. **An address is personal data,** so nothing else is recorded with one, and it is deleted together with its entry.

## What is stored

- Passwords, sessions, personal links and keys are stored only as hashes. A password is hashed with PBKDF2-HMAC-SHA512 and 220,000 rounds, as OWASP recommends. One from an older version gets
  the new number at its next sign-in
- **The key of an authenticator app is stored as it is,** because a code can only be checked with it. So protect the database and its backups

## Adding a provider

A provider is one class with `ISignInProvider` in `src/Hub/SignIn`, registered in `SignInSetup`:

- `Name` is part of every link, so it can never change
- `Describe` says what the sign-in page offers
- `Map` adds its addresses. When it knows who the person is, it calls `SessionService.StartAsync` with its name and the permanent id. The rest is the same as for `local`
- It has to ask for a second factor itself
- `--sign-in local,<name>` turns it on. Accounts, roles, sessions and tables do not change. `InventedProvider` in the tests is an example

The page where an administrator links an account to another provider comes with the first of them.
