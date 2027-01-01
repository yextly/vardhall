# Install

For a look on your own computer, [try it](Try-it.md) with Docker Compose. This page is for an installation that others use.

- **On one server, use the [Compose project](One-server.md).** It has everything, with the proxy
- **On Kubernetes, use the [Helm chart](Kubernetes.md).** It has everything except the proxy

The rest of this page is for an installation that you build yourself. It needs [Dependency-Track](https://dependencytrack.org) 5.1 or later, a PostgreSQL database, and a proxy that speaks HTTPS.

Each release publishes the images `yextly/vardhall-hub`, `yextly/vardhall-dependency-track-plugin`, `yextly/vardhall-end-of-life-plugin`, `yextly/vardhall-fixed-versions-plugin` and `yextly/vardhall-kubernetes-plugin` on Docker Hub, with its version as the tag. To build one from the source:

```bash
docker build -t vardhall-hub -f src/Hub/Dockerfile .
```

The hub has the pages, and is the only part that people and pipelines reach. Only the [plugin](Plugins.md) for Dependency-Track is required. Without the others, the pages miss the support dates, the false alarms or
the Kubernetes APIs.

## Start it

These commands run it from the source, with the .NET 11 SDK. The [images](#containers) take the same options and variables.

1. **Run [`vardhall configure`](Commands.md#configure)** on Dependency-Track, before anything is uploaded. Then Dependency-Track loads the vulnerabilities at its next planned time. **Until the first load is over, the pages show too few or none,** and what attackers use is not known
2. Start the plugins. All of them, and the hub, get the same `VARDHALL_PLUGIN_KEY` of at least 32 random characters. The key of Dependency-Track is **another one than in step 1,** with [these permissions](Plugins.md#the-plugin-for-dependency-track):

   ```bash
   export VARDHALL_PLUGIN_KEY=...              # such as from "openssl rand -hex 32"
   export VARDHALL_DEPENDENCY_TRACK_KEY=...    # the one that cannot change settings
   dotnet run --project src/DependencyTrackPlugin -- --dependency-track https://dependency-track.example.com --urls http://127.0.0.1:5100
   ```

3. In another terminal, prepare the database, and start the hub:

   ```bash
   export VARDHALL_PLUGIN_KEY=...
   export VARDHALL_DATABASE='Host=localhost;Database=vardhall;Username=vardhall;Password=...'
   dotnet run --project src/Hub -- setup --password-file "$HOME/vardhall-first-password"
   dotnet run --project src/Hub -- --plugins http://127.0.0.1:5100
   ```

4. Open <http://localhost:5000>, and sign in as `admin` with the password in the file. Leave the code empty this one time. Then choose a password, add an authenticator app, and delete the file

## Before others can reach it

- [ ] **HTTPS in front of the hub.** Browsers do not keep the session without it, except on `localhost`. Let the proxy redirect or refuse plain HTTP, and send `Strict-Transport-Security`
- [ ] `--AllowedHosts vardhall.example.com` limits the names that the hub answers to
- [ ] `--proxy-network 192.0.2.0/24` names the network of the proxy, and nothing but proxies. Without it, everybody counts as one client for the [limits of the sign-in](Sign-in.md#limits). The proxy has to add the address of
  the client to `X-Forwarded-For`, or replace the header
- [ ] The proxy limits the requests of each client
- [ ] **Only the hub reaches the plugins,** and only its plugin reaches Dependency-Track. The answers are not encrypted without a certificate
- [ ] `SSL Mode=VerifyFull` in `VARDHALL_DATABASE`, unless both are in the same private network, and a `Maximum Pool Size` below what the database allows, such as 50
- [ ] A backup of the database, protected like the database itself. The keys of the authenticator apps are in it
- [ ] A second administrator

## Containers

- They answer on port 8080
- They have no shell, run with an ordinary account and write nothing, so the file system can be read-only, with an empty `/tmp`
- The hub needs a direct connection to the database, or a pooler such as PgBouncer in session mode, because it holds a lock while it uploads the SBOM of a VM. `setup` needs a direct one. The account with the number 1654 has to be able to write the file with the password
- These plugins need the internet, and only these hosts:

  | Plugin | Hosts |
  | --- | --- |
  | Support dates | `endoflife.date` |
  | Fixed versions | `security-metadata.canonical.com`, `builds.dotnet.microsoft.com` |
  | Kubernetes | `raw.githubusercontent.com` |

- Restart the hub when `/alive` does not answer. Send it no requests while `/health` fails, which means that it does not reach its database. **Do not use `/health` for restarts,** because they do not help then. With `--AllowedHosts`, both
  need one of these names in the header `Host`

## The command-line tool

The [README](../../README.md#use-the-command-line-tool) says how to download `vardhall` and check it with `SHA256SUMS`.

For releases after 0.1.0, the [GitHub CLI](https://cli.github.com) can also prove that the release workflow of this repository built a file. Sign in once with `gh auth login`:

```bash
gh attestation verify vardhall-linux-x64 --repo yextly/vardhall --signer-workflow yextly/vardhall/.github/workflows/release.yaml
```

## Update

1. Make a backup of the database
2. Update the hub, the plugins and the command `vardhall` together. With parts of different versions, [VMs](Commands.md#a-vm) can be shown as applications
3. **Run `setup` again,** before the hub starts. It brings the tables up to date, and never makes a second administrator
4. Run [`vardhall configure`](Commands.md#configure) again with the new file, because the recommended settings can change
5. Compare the permissions of the key of Dependency-Track with [the list](Plugins.md#the-plugin-for-dependency-track), because a new version can need more

**To go back,** stop the hub, restore the backup, and start all the parts of the version before. Without the backup, a hub that does not know the new tables refuses to start and changes nothing, and so do `setup` and `recover`. Releases up to 0.2.0 do not check this. The version before shows the VMs that Dependency-Track has as applications.

## Options of the hub

| Option | Does |
| --- | --- |
| `--plugins <address>,<address>` | The plugins |
| `--kubernetes-version 1.33` | The oldest release of Kubernetes that you run, when not every cluster has an SBOM |
| `--support-dates <file>` | [Your own support dates](Plugins.md#your-own-support-dates) |
| `--rules-directory <directory>` | [Rules from files](Rules.md#rules-in-files) |
| `--false-alarms:<check>=<mode>` | How [false alarms](False-alarms.md#settings) are used |
| `--audit-days 365` | How long the audit log is kept. The default is 90 |
| `--test-mode true` | No authenticator codes. [Never for real data](Sign-in.md#test-mode) |

When no administrator can sign in any more, this prints a link that works for 15 minutes. It ends the old password and the open sessions at once:

```bash
docker exec <container> dotnet vardhall-hub.dll recover --account admin    # in a container
dotnet run --project src/Hub -- recover --account admin                    # from the source
```

For a look without accounts and a database, `--environment Development --sign-in none` works on your own computer only. Nobody can upload or link there.

## Something is missing on the pages

| What you see | Cause |
| --- | --- |
| Nothing is in use | Run [`vardhall link`](Commands.md#link) |
| Builds are missing | When access to projects is limited in Dependency-Track, its key needs access to all of them. Nothing else says so |
| Nothing is "not checked" | The policies of the [recommended settings](Hub.md#settings-of-dependency-track) are missing |
| Data are old or missing | The page "Plugins" shows the state of each plugin. Pages are read again after 5 minutes |
