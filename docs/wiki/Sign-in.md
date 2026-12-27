# Sign-in

Vardhall shows the weak points of every environment, so nobody reads anything without an account or a key.

## Decisions

- **How a person proves who they are is a provider.** The first one is `local`: accounts with a password and the code of an authenticator app
- **A provider only says who somebody is.** What this person may do is decided by Vardhall, with the role of the account
- **An account is found only by its link:** the name of the provider and the permanent id of the person there. Never by a name or an email address, because those can go to
  somebody else
- **No account is ever created by signing in.** An administrator creates it
- **Pipelines use keys.** A key stands for no person, so it is no provider
- **In production, a password alone opens nothing.** Every installation counts as production unless it says otherwise

## Roles

| Role | May |
| --- | --- |
| Viewer | Read everything |
| Editor | Also decide about findings, when that is built. Until then the same as a viewer |
| Administrator | Also manage accounts and keys, and read the audit log |

There are no limits for single environments yet. **Everybody who can sign in sees all of them.**

## Accounts

1. An administrator adds the account, and gets a personal link
2. The person opens the link, chooses a password, and adds an authenticator app. The link works once, and for 24 hours
3. After that, the person signs in with user name, password and code

- A lost password or authenticator app needs a new personal link. The old ones work until it is used, so block the account when somebody else has them
- Five wrong attempts lock an account for five minutes. Every refusal gives the same answer, so nobody learns which accounts exist
- A session ends after eight hours. Blocking an account ends its sessions at the next request
- An account that nobody used for 90 days is blocked. The administrator who signed in last never is
- The last administrator cannot be blocked, or get another role

## Keys

| For | May |
| --- | --- |
| Uploading SBOMs | Send SBOMs with `vardhall upload`, and ask whether they were imported |
| Marking builds in use | Run `vardhall mark`. Its answer names the builds that change |
| Reading | Read what the pages show, and run `vardhall affected` |

Each opens only its own line. The commands take the key from `VARDHALL_HUB_KEY`. Other programs send it in the header `Authorization: Bearer <key>`.

A key is shown once, ends after a year at most, and can be revoked. No key can manage accounts or keys.

## What is recorded

Sign-ins, refused ones included, and every change of an account or key, for 90 days by default. The name that somebody typed is recorded only when there is such an account,
because people type passwords into that field by mistake.

## What is stored

- Passwords, sessions, personal links and keys are stored only as hashes
- **The key of an authenticator app is stored as it is,** because a code can only be checked with it. So protect the database and its backups

## Adding a provider

A provider is one class with `ISignInProvider` in `src/Hub/SignIn`, registered in `SignInSetup`:

- `Name` is part of every link, so it can never change
- `Describe` says what the sign-in page offers
- `Map` adds its addresses. When it knows who the person is, it calls `SessionService.StartAsync` with its name and the permanent id. The rest is the same as for `local`
- It has to ask for a second factor itself
- `--sign-in local,<name>` turns it on. Accounts, roles, sessions and tables do not change. `InventedProvider` in the tests is an example

The page where an administrator links an account to another provider comes with the first of them.
