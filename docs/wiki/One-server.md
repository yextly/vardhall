# One server

A Docker Compose project installs everything on one server: the hub and all plugins, PostgreSQL, Dependency-Track, and [Caddy](https://caddyserver.com) as the proxy that speaks HTTPS. It uses the released images, and builds nothing. **It is a preview:** try the update and the restore before you rely on it. **Releases up to 0.2.0 do not have it.**

It needs Linux on x64 with Docker 26 or later, its Compose plugin 2.40 or later, 8 GB of memory and 20 GB of disk, and a name that leads to the server. For a cluster, use [Kubernetes](Kubernetes.md).

## Install

An empty Ubuntu server, 22.04 or later, first needs Docker, and your account the right to use it. Sign in again after this. For another Linux, see the [documentation of Docker](https://docs.docker.com/engine/install/), also about [that right](https://docs.docker.com/engine/install/linux-postinstall/), which is as much as the one of `root`:

```bash
sudo apt-get update
sudo apt-get install docker.io docker-compose-v2
sudo usermod --append --groups docker "$USER"
```

Choose a version from the [releases](https://github.com/yextly/vardhall/releases). The account that runs these commands owns the files with the secrets:

```bash
VERSION=1.2.3
curl -fLO https://github.com/yextly/vardhall/releases/download/v$VERSION/vardhall-compose-$VERSION.tar.gz
```

Before you unpack it, the [GitHub CLI](https://cli.github.com) can prove that the release workflow of this repository made the file:

```bash
gh attestation verify vardhall-compose-$VERSION.tar.gz --repo yextly/vardhall --signer-workflow yextly/vardhall/.github/workflows/release.yaml
```

```bash
tar -xzf vardhall-compose-$VERSION.tar.gz
cd vardhall-compose
cp .env.example .env
mkdir -p own/https
```

1. Write the name of the host into `.env`, and choose the certificate:
   - `VARDHALL_CERTIFICATE=own`: copy your files to `own/https/certificate.pem` and `own/https/key.pem`. The first one also has all certificates between yours and its authority
   - `VARDHALL_CERTIFICATE=automatic`: Let's Encrypt gives a certificate, and it is renewed by itself. The authority has to reach port 80 or 443 of this server from the internet. **It publishes the name of the host in a public list.** `VARDHALL_ACME_DIRECTORY` names another authority, such as one of your own
2. Start it. The first time takes some minutes:

   ```bash
   ./start.sh
   ```

3. Print the end of a link, which works once and for 15 minutes. Open it behind the address, such as `https://vardhall.example.com/link#...`, choose a password, and add an authenticator app:

   ```bash
   docker compose exec hub dotnet vardhall-hub.dll recover --account admin
   ```

4. Go through "[Before others can reach it](#before-others-can-reach-it)"

**Always start it with `./start.sh`,** also after each change of a file here. It is safe to run again. `docker compose stop` stops everything, and after a restart of the server everything starts by itself.

Before it changes anything, it checks the settings that it needs, the secrets, and that your certificates and JSON files can be read. A wrong value in a JSON file or in `own/plugins.env` shows only when the part that uses it starts. Then `./start.sh` or the pages show the problem.

Dependency-Track starts to load its lists of vulnerabilities at once. **Until the first load is over, the pages show too few or none.**

## Before others can reach it

- [ ] **A backup** that runs by itself, and that somebody tried to restore
- [ ] A second administrator
- [ ] **A limit for the requests of each client,** when the server can be reached from the internet. The included proxy has none. Vardhall itself limits only [the sign-in](Sign-in.md#limits). Use the firewall or the protection of your network
- [ ] **A firewall in front of the server,** when only some networks may reach it. Docker opens the ports 80 and 443 past the rules of `ufw`. `VARDHALL_LISTEN` names one address of the server that answers
- [ ] **A rule for the way out,** when something in your network must not be reached from here. The network of Dependency-Track and the three plugins that read the internet also leads to private addresses, and so does the one of the proxy. In a cloud, `169.254.169.254` gives the identity of the server to who asks. Compose cannot close that. Use the rules of your network, or the chain `DOCKER-USER` of the [Docker firewall](https://docs.docker.com/engine/network/firewall-iptables/). This closes that address for all containers of the server. **It is gone after a restart of the server,** so let a service of systemd do it each time after Docker started:

  ```bash
  sudo iptables -I DOCKER-USER -d 169.254.169.254 -j DROP
  ```

- [ ] **Only trusted people have an account on this server.** Each one reaches all parts from there, also the hub without the proxy. Who may use Docker can read all data and secrets, and can become an administrator of Vardhall
- [ ] **No other proxy in front,** if you can. With one, everybody counts as one client for the [limits of the sign-in](Sign-in.md#limits), and the audit log has the address of that proxy

The rest of the [list for all installations](Install.md#before-others-can-reach-it) is done: HTTPS with a redirect, the name of the host, the network of the proxy, and closed networks for all other parts. Only the proxy has open ports.

## Your files

Vardhall reads these files in the folder `own`. All are optional, except the certificate with `VARDHALL_CERTIFICATE=own`. Copy them there, because links are refused. Run `./start.sh` after a change:

| File | What it is for |
| --- | --- |
| `https/certificate.pem`, `https/key.pem` | The address of Vardhall |
| `certificates/*.pem` and `*.crt` | Authorities that all parts trust in addition, such as the one of a proxy that replaces certificates. As text (PEM) |
| `support-dates.json` | [Your own support dates](Plugins.md#your-own-support-dates) |
| `rules/*.json` | [Rules in files](Rules.md#rules-in-files) |
| `plugins.env` | Options of the three plugins that read the internet, one in each line and without `--`, such as `ubuntu-releases=noble,resolute`. [Plugins](Plugins.md) has all |
| `dependency-track.json` | [Settings of Dependency-Track](Hub.md#settings-of-dependency-track), in place of `files/dependency-track.json`. Copy that one, and change it, such as for more kinds of packages |

`.env.example` has the options of the hub, and the ports.

Dependency-Track **never asks a public package registry,** so the names of your packages stay inside. It also refuses private addresses. For a registry of your own, first add it in Dependency-Track, then its name to `registries` in `dependency-track.json`, and its address to `VARDHALL_DEPENDENCY_TRACK_DESTINATIONS` when that is private.

## Secrets

`./start.sh` makes the files that are missing in the folder `secrets`, once, and never changes them. To use your own, write them before the first start:

| File | Content |
| --- | --- |
| `vardhall-database-password`, `dependency-track-database-password` | 16 or more letters, digits, `_` and `-` |
| `secret-store-key` | From `openssl rand -base64 32`. It encrypts the passwords that somebody stores in Dependency-Track |
| `administrator.env` | `VARDHALL_DEPENDENCY_TRACK_PASSWORD=` and 16 or more letters, digits, `_` and `-`. For the account `admin` of Dependency-Track |
| `plugin.env` | `VARDHALL_PLUGIN_KEY=` and 32 or more letters, digits, `_` and `-` |

Only their owner can read them, and each container gets only those that it needs. The two files `.env` become variables of their containers, which `docker inspect` shows.

**They belong to the data.** Do not change them later. When one is missing, `./start.sh` stops, and you need the backup.

## Backup and restore

**Nothing makes a backup by itself.** This makes a new folder with both databases, the secrets, and your files, and reads the databases back:

```bash
./backup.sh
```

- It writes to `backups`, or to another folder: `./backup.sh /mnt/safe/vardhall`. **Keep a copy on another computer,** and protect it like the secrets
- **A folder that ends with `.partial` is not a backup,** because something stopped it
- It never deletes an older one, so look at the free space
- Vardhall keeps running. For a backup each night, use `cron` or a timer of systemd, and let it tell you when the command fails

Dependency-Track keeps only SBOMs that wait to be imported outside of its database. They are not in the backup, so upload again what was uploaded in the last minutes before it.

**When the server was lost,** unpack the files of the same version on the new one, as above. Then bring back your files and the secrets, before you start anything. The first line names the backup:

```bash
folder=/mnt/safe/vardhall/2026-01-31-093000
cp -r "$folder/.env" "$folder/secrets" "$folder/own" .
```

**The next commands delete the data that Vardhall has now,** and bring back those of the backup, on a new server or on the same. A dump that is missing or cut off stops them before they change anything:

```bash
folder=backups/2026-01-31-093000
(
  set -e
  test "${folder%.partial}" = "$folder"
  test -s "$folder/vardhall.dump"
  test -s "$folder/dtrack.dump"
  test -s "$folder/version"
  if [ "$(cat "$folder/version" version | sed 's/-/~/' | sort -V | tail -1)" != "$(sed 's/-/~/' version)" ]; then
    echo "The backup is of version $(cat "$folder/version"), which is newer than the files here, $(cat version). Unpack the files of the backup's version here, and write that version into .env"
    exit 1
  fi
  diff -r "$folder/secrets" secrets
  ./start.sh database
  for database in vardhall dtrack; do
    docker compose exec -T database pg_restore --file /dev/null < "$folder/$database.dump"
  done
  docker compose stop proxy hub dependency-track-plugin dependency-track
  for database in vardhall dtrack; do
    docker compose exec -T database dropdb --force --if-exists $database
    docker compose exec -T database createdb --owner $database $database
    docker compose exec -T database pg_restore --exit-on-error --dbname $database < "$folder/$database.dump"
  done
  ./start.sh
  echo "The data of $folder are back"
)
```

Without the last message, correct what failed, and run it again.

**When `./start.sh` ran on the new server before the secrets were back,** it made others, and the databases have those. The restore then ends with "password authentication failed" in the logs. Bring back the secrets, and begin again with empty databases. **This deletes all data that Vardhall has on this server,** but not the backup:

```bash
docker compose down --volumes
```

After that, run the commands of the restore again.

## Update

1. Make a [backup](#backup-and-restore)
2. Unpack the files of the new version over the old ones. Your files, the secrets and the data stay
3. Write the new version into `.env`, and look in `.env.example` for new settings
4. Run `./start.sh`. Vardhall is away until the new version runs
5. Update the command `vardhall` too

**To go back,** unpack the files of the version before, write that version into `.env`, and [restore](#backup-and-restore) the backup from before the update.

**A new major version of PostgreSQL** refuses the data of the old one. The release notes say when a version of Vardhall has one. Then do this instead:

1. `docker compose stop proxy`, so that nothing new comes in
2. `./backup.sh`. Go on only when it says that the backup is complete
3. `docker compose down`
4. Unpack the new files, and write the new version into `.env`
5. `docker volume rm vardhall-production_database`. **This deletes both databases of this server.** From here on, only the backup has them
6. [Restore](#backup-and-restore) the backup

## Something does not work

| What you see | What to do |
| --- | --- |
| `./start.sh` ends with an error | The message says what to correct. `docker compose logs --tail 50 <name>` shows more about one part |
| "Pool overlaps" or "invalid pool request" | The network of the proxy is in use. Choose another private one with `VARDHALL_PROXY_NETWORK`, such as `10.99.7.0/28` |
| The browser does not trust the certificate, with `automatic` | `docker compose logs proxy` says why the authority refused it |
| "KEK keyset mismatch", or "password authentication failed" | The secrets do not belong to the data. Restore those of the backup, or see the end of "[Backup and restore](#backup-and-restore)" |
| "it is not sure that its public package registries are off" | Dependency-Track was started without the steps before it, such as after a `./start.sh` that failed. Run `./start.sh`, and correct what it says |

This stops Vardhall, and **deletes all data.** The folders here stay:

```bash
docker compose down --volumes
```
