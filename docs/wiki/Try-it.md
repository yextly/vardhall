# Try Vardhall on your computer

The folder [`compose`](../../compose) has everything in containers: the pages, both plugins, Dependency-Track and a database. It needs only Docker, with about 4 GB of memory.
**It is not for a real installation.** The passwords of the databases are in the files, and nothing makes a backup.

## Start it

Run all commands in the folder `compose`:

```bash
docker compose run --rm --build prepare
docker compose up -d --build
docker compose run --rm --no-deps --entrypoint cat prepare /keys/first/first-password.txt
```

1. `prepare` starts Dependency-Track without internet, applies the [recommended settings](../../README.md#configure-dependency-track), and makes the keys. The first time takes some
   minutes. Dependency-Track never asks a public service about your packages, because this comes first. When it was interrupted, run it again
2. The last command shows the first password. Open <http://localhost:5000> and sign in as `admin` with it. Then choose your own. The trial asks for no authenticator app
3. Delete the file with the first password:

```bash
docker compose run --rm --no-deps --entrypoint rm prepare /keys/first/first-password.txt
```

- For another port, write `VARDHALL_PORT=5080` in the file `compose/.env` before you start
- The trial runs in [test mode](Sign-in.md#test-mode). To sign in as in production, with an authenticator app, write `TEST_MODE=false` in `compose/.env`
- If the sign-in does not stay in Safari, use another browser. Safari may not keep a session at an address without HTTPS

## Add the examples

The examples are invented. Make two keys on the page "Keys": one for "Uploading SBOMs", and one for "Marking builds in use". Then, in Bash:

```bash
VARDHALL_HUB_KEY=<key for uploading> docker compose run --rm --entrypoint sh vardhall upload.sh
VARDHALL_HUB_KEY=<key for marking> docker compose run --rm --entrypoint sh vardhall mark.sh
```

In PowerShell:

```powershell
$env:VARDHALL_HUB_KEY = '<key for uploading>'
docker compose run --rm --entrypoint sh vardhall upload.sh
$env:VARDHALL_HUB_KEY = '<key for marking>'
docker compose run --rm --entrypoint sh vardhall mark.sh
```

Pages keep what they read for five minutes. After that, "End of life" shows that .NET 6, Node.js 18 and Ubuntu 20.04 in the environment `contoso/test` get no more security fixes, and that
only Node.js is also in the newest build.

## Add many more

The examples are few. `generate.ps1` makes about 130 invented builds: 10 products with 4 versions each, their applications and Helm charts, 3 bundles, and 8 environments on 2 clusters. It
uploads them and marks what is in use, which takes some minutes. In Bash, with the same two keys:

```bash
export VARDHALL_HUB_KEY=<key for uploading> VARDHALL_MARK_KEY=<key for marking>
docker compose run --rm --entrypoint pwsh vardhall -File generate.ps1
```

In PowerShell, set `$env:VARDHALL_HUB_KEY` and `$env:VARDHALL_MARK_KEY` first. The second command is the same.

| Option | Does |
| --- | --- |
| `-Products 50 -Versions 6 -Environments 20` | Changes how much there is |
| `-FromOsv` | Asks [OSV](https://osv.dev) for the versions of each package with the most known vulnerabilities, instead of a fixed list. It sends only the names of public packages, and needs internet |

- The names of products and customers are invented. **The packages are real,** and the older ones have known vulnerabilities. They appear after you [load them](#load-the-vulnerabilities)
- It has .NET 6, 8 and 10, Node.js 18, 22, 24 and 26, and Ubuntu 20.04 to 26.04, so "End of life" has lines that ended and lines that are supported
- Some charts use APIs that Kubernetes 1.33 does not have any more. For another version, write `KUBERNETES_VERSION=1.36` in `compose/.env`
- One container in use has no SBOM, and some libraries cannot be identified. Vardhall has to say so, and never show them as safe
- The same options give the same builds, so it can run again

## Add your own SBOMs

`VARDHALL_FILES` is the folder that the command can read. This uploads one file of it, in Bash:

```bash
export VARDHALL_HUB_KEY=<key for uploading> VARDHALL_FILES=/home/ada/sboms
docker compose run --rm vardhall upload --sbom shop.cdx.json --name registry.example.com/web/shop --version 1.4.0 --latest --hub http://hub:8080
```

In PowerShell, set `$env:VARDHALL_HUB_KEY` and `$env:VARDHALL_FILES` first. The command is the same.

## Load the vulnerabilities

Until now, Dependency-Track has no internet and knows no vulnerabilities. This lets it load them. It does not start when `prepare` did not finish:

```bash
docker compose -f compose.yaml -f online.yaml up -d
```

- It loads them every day at 03:00 UTC. For another time, write `LOAD_AT=30 14 * * *` in `compose/.env`. That is 14:30 UTC, so the first time does not have to wait
- The first time takes about ten minutes, and needs some gigabytes on the disk
- Builds that are there already get their vulnerabilities later. To see them at once, upload the SBOMs again
- **Every command without `online.yaml` can take the internet away again,** such as `prepare` and `docker compose up -d`. Run this one again after them

## When a company checks HTTPS

Some networks replace the certificates of web sites with their own. The containers do not know those, so no support dates and vulnerabilities are loaded. Put the certificates of the
company in `compose/certificates`, as text files (PEM) that end with `.pem` or `.crt`. Then start again, with `--force-recreate` at the end of the command.

This helps only the containers that run. Building the images loads packages from nuget.org, and that needs a network where Docker can reach it.

## Stop it

| Command | Does |
| --- | --- |
| `docker compose stop` | Stops it. `docker compose start` goes on |
| `docker compose --profile tools down -v` | Deletes the containers and **all data** |

- After you deleted the data, delete the folder `keys` too, because its keys open nothing any more. On Linux, that needs `sudo rm -r keys`
- After an update of the source, run the first two commands of the start again. They keep the data
- If the first start was interrupted and the database is never healthy, delete the data and `keys`, and start again
