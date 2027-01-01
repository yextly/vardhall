# Vardhall on Kubernetes

Installs the hub of [Vardhall](https://github.com/yextly/vardhall) and its four plugins, with a PostgreSQL and a [Dependency-Track](https://dependencytrack.org) that are only for it. Each of the two can also be [your own](#your-own-postgresql-or-dependency-track). [The wiki](https://github.com/yextly/vardhall/blob/main/docs/wiki/Kubernetes.md) says which releases have the chart, how to verify and update it, and how to use it with Argo CD and Flux.

## Install

```yaml
# values.yaml
host: vardhall.example.com
proxyNetworks: [192.0.2.0/24]
networkPolicies:
  # Where the controller of the Ingress runs
  proxy: [{ namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: nginx-ingress } } }]
ingress:
  enabled: true
  className: nginx
  # These two are for the controller of F5. Others have settings of their own
  annotations:
    nginx.org/client-max-body-size: 30m
    nginx.org/proxy-read-timeout: 120s
  tlsSecret: vardhall-tls
```

The second command stores the certificate for the Ingress:

```bash
kubectl create namespace vardhall
kubectl --namespace vardhall create secret tls vardhall-tls --cert vardhall.crt --key vardhall.key
helm install vardhall oci://ghcr.io/yextly/charts/vardhall --version 1.2.3 --namespace vardhall --values values.yaml --wait --timeout 15m
```

Replace `1.2.3` with the version that you want. The images have the same one. With the source, `charts/vardhall` and `--set image.tag=1.2.3` take the place of the address and the version.

**With Argo CD, or another tool that only renders the chart, make the three [Secrets](#secrets) before.** Otherwise each rendering has new passwords, and the next one locks Vardhall out of its database. Flux installs with Helm itself, so there the chart keeps its Secrets.

[values.yaml](values.yaml) explains all settings. For the first sign-in, or when nobody can sign in anymore, this prints a link that works once, for 15 minutes:

```bash
kubectl --namespace vardhall exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin
```

The log of the setup names a file with a first password. Ignore it: nobody can read that file here.

The vulnerabilities load by themselves, which takes 15 to 20 minutes. What is uploaded before that has fewer findings until the next night.

## Secrets

Without a name in `existingSecret`, the chart makes a Secret with random values at the first installation, and never changes it. To use one of your own, make it before the first installation:

| Setting | Keys |
| --- | --- |
| `postgresql.existingSecret` | `vardhall-password` and `dependency-track-password`, only letters, digits, `_` and `-` |
| `dependencyTrack.existingSecret` | `administrator-password`, not `admin`, and `secret-store-key`, which encrypts the passwords that somebody stores in Dependency-Track |
| `pluginKey.existingSecret` | `plugin-key`, at least 32 characters |

```bash
kubectl --namespace vardhall create secret generic my-postgresql --from-literal=vardhall-password=$(openssl rand -hex 32) --from-literal=dependency-track-password=$(openssl rand -hex 32)
kubectl --namespace vardhall create secret generic my-dependency-track --from-literal=administrator-password=$(openssl rand -hex 32) --from-literal=secret-store-key=$(openssl rand -base64 32)
kubectl --namespace vardhall create secret generic my-plugin-key --from-literal=plugin-key=$(openssl rand -hex 32)
```

**The random values are also in the release that Helm stores** in the namespace, and `helm get manifest` and `helm upgrade --dry-run=server` print them. Add `--hide-secret` to the second one. Where a pipeline shows what the chart renders, use Secrets of your own: the chart only has their names.

To change a password, make a Secret of your own, and name it. Do not change the one that the chart made: `helm rollback` can then fail, or bring the old value back. The next commands also write the new values into the data.

They fit only the data that were made with them. **When one is missing, `helm upgrade` stops and changes nothing.** Restore it from the [backup](#backup-and-restore). Without one, make all three as above, name them in `existingSecret`, and run `helm upgrade` **without `--wait`**, because nothing can start yet. Then write their values into the data that you still have, and restart everything:

```bash
value() { kubectl --namespace vardhall get secret "$1" --output go-template="{{index .data \"$2\" | base64decode}}"; }
sql() { kubectl --namespace vardhall exec -i vardhall-postgresql-0 --container postgresql -- psql --set ON_ERROR_STOP=1 "$1"; }

kubectl --namespace vardhall rollout status statefulset/vardhall-postgresql --timeout 5m
sql postgres <<SQL
ALTER ROLE vardhall PASSWORD '$(value my-postgresql vardhall-password)';
ALTER ROLE dtrack PASSWORD '$(value my-postgresql dependency-track-password)';
SQL

sql dtrack <<SQL
CREATE EXTENSION IF NOT EXISTS pgcrypto;
UPDATE "USER" SET "PASSWORD" = crypt(encode(sha512('$(value my-dependency-track administrator-password)'), 'hex'), gen_salt('bf', 14)) WHERE "USERNAME" = 'admin';
DROP EXTENSION pgcrypto;
DELETE FROM "SECRET";
DELETE FROM "CONFIGPROPERTY" WHERE "PROPERTYNAME" = 'kek-keyset-key-ids';
SQL

kubectl --namespace vardhall rollout restart statefulset,deployment --selector app.kubernetes.io/name=vardhall
```

Nobody can read what the old key encrypted, so whoever stored a password in Dependency-Track has to do it again. With a Dependency-Track of your own, leave out the part `sql dtrack`.

A Secret that is there but wrong shows in the logs: "KEK keyset mismatch" is a wrong `secret-store-key`, and "password authentication failed" names the account of the database.

## Your own PostgreSQL or Dependency-Track

For PostgreSQL, make an empty database for Vardhall, and one for Dependency-Track when that is installed with Vardhall. Each has an account that owns it.

```yaml
postgresql:
  install: false
  existingSecret: my-postgresql
```

The key `connection` of the Secret has one line, such as `Host=postgresql.example.com;Database=vardhall;Username=vardhall;Password=...;SSL Mode=VerifyFull;Maximum Pool Size=50`. The Dependency-Track of the chart also needs the keys `dependency-track-url`, such as `jdbc:postgresql://postgresql.example.com:5432/dtrack?sslmode=verify-full&sslrootcert=/certificates/postgresql.crt`, `dependency-track-username` and `dependency-track-password`. The file is one of `certificates.configMap`, and is needed for a public authority too. An option of this address that the chart cannot check stops the start, and the log of the container `registries` names it.

Dependency-Track has to be 5.1 or later, without an address outside. Run [`vardhall configure`](https://github.com/yextly/vardhall/blob/main/docs/wiki/Commands.md#configure) on it, **before anything is uploaded.** The key `reading-key` of the Secret is another key than for `configure`, with [these permissions](https://github.com/yextly/vardhall/blob/main/docs/wiki/Plugins.md#the-plugin-for-dependency-track).

```yaml
dependencyTrack:
  install: false
  address: http://dependency-track-api-server.dependency-track:8080
  existingSecret: my-dependency-track
networkPolicies:
  dependencyTrack:
    - to: [{ namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: dependency-track } } }]
      ports: [{ port: 8080 }]
```

A switch only decides what runs. The data do not move from one to the other, and those of the included one stay in the cluster.

## The included Dependency-Track

The chart applies the [recommended settings](files/dependency-track.json), with your changes in `dependencyTrack.settings`, before Dependency-Track gets any data and again at each start of the plugin. **It never asks a public package registry,** so the names of your packages stay inside. It only downloads lists of vulnerabilities. An update of Dependency-Track can add registries that are on: they are switched off before its server starts, and when that is not possible, it does not start.

It has no web page of its own, because Vardhall shows the findings. An administrator reaches its API like this, and then signs in as `admin` at `http://127.0.0.1:8080/api/v1/user/login`:

```bash
kubectl --namespace vardhall port-forward service/vardhall-dependency-track 8080
kubectl --namespace vardhall get secret vardhall-dependency-track --output go-template='{{index .data "administrator-password" | base64decode}}'
```

For a registry of your own, first add it there, and then its name to `dependencyTrack.settings.registries`, such as `NUGET/contoso`. The plugin does not start while Dependency-Track does not have it. When it has a private address or another port than 443, the network rules block it. This list replaces the whole default one, so keep the first entry, which is the one of `values.yaml`:

```yaml
networkPolicies:
  internet:
    - ports: [{ protocol: TCP, port: 443 }]
      to:
        - ipBlock:
            cidr: 0.0.0.0/0
            except: [0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10, 127.0.0.0/8, 168.63.129.16/32, 169.254.0.0/16, 172.16.0.0/12, 192.0.0.0/24, 192.168.0.0/16, 198.18.0.0/15, 224.0.0.0/3]
        - ipBlock: { cidr: 2000::/3, except: [2002::/16] }
    # Your registry
    - ports: [{ protocol: TCP, port: 8443 }]
      to: [{ ipBlock: { cidr: 192.0.2.20/32 } }]
```

It applies to the three other plugins too, so they can also reach the registry.

**Do not change the password there:** the plugin signs in with the one of the Secret.

## Backup and restore

**Nothing makes a backup by itself.** These commands are for the PostgreSQL of the chart. Both databases and the three Secrets belong together, and `tables.txt` says which updates the tables had until then. Each dump is read back completely, so one that is cut off is noticed at once. When a Secret is your own, replace its name:

```bash
folder=vardhall-$(date +%Y-%m-%d-%H%M)
(
  set -e
  umask 077
  test ! -e "$folder"
  mkdir "$folder.partial"
  kubectl --namespace vardhall get secrets vardhall-postgresql vardhall-dependency-track vardhall-plugin-key --output yaml > "$folder.partial/secrets.yaml"
  for database in vardhall dtrack; do
    kubectl --namespace vardhall exec vardhall-postgresql-0 --container postgresql -- pg_dump --format custom $database > "$folder.partial/$database.dump"
    kubectl --namespace vardhall exec -i vardhall-postgresql-0 --container postgresql -- pg_restore --file /dev/null < "$folder.partial/$database.dump"
    kubectl --namespace vardhall exec vardhall-postgresql-0 --container postgresql -- psql --quiet --no-align --tuples-only --set ON_ERROR_STOP=1 --dbname $database \
      --command "SELECT query_to_xml(format('SELECT * FROM %s ORDER BY 1', oid::regclass), true, false, '') FROM pg_class WHERE relname IN ('__EFMigrationsHistory', 'flyway_schema_history', 'dex_schema_history') ORDER BY relname" >> "$folder.partial/tables.txt"
  done
  mv "$folder.partial" "$folder"
  echo "The backup in $folder is complete"
)
```

**A folder that ends with `.partial` is not a backup,** because something stopped it. Keep the folder in a safe place: `secrets.yaml` has the passwords, and the key that opens the ones in Dependency-Track.

**With a Dependency-Track of your own,** back that one up yourself. The database `dtrack` is still there, but empty, or with the data of the included one from before you switched. The commands stay the same. **With a PostgreSQL of your own,** the whole backup is your own work: both databases with your tools, at about the same time, and the Secrets. Before you restore them, stop Vardhall with the commands `scale` and `wait` from below, and start it again with the last `scale` and the `rollout restart`.

To restore after everything was lost, first create the Secrets with `kubectl --namespace vardhall create -f secrets.yaml`, and install the same version with the same values, but without `--wait`. When Vardhall is still there, start here. **A tool that keeps the cluster as it is in Git has to stop first,** otherwise it starts Vardhall again in the middle: turn off the automatic sync of Argo CD, or suspend the `HelmRelease` of Flux.

**This deletes the data that Vardhall has now.** Make a backup of them before, unless you are sure that nobody needs them. The first line names the backup to restore. A dump that is missing or cut off stops the commands before they change anything:

```bash
folder=vardhall-2026-01-31-0930
(
  set -e
  test "${folder%.partial}" = "$folder"
  test -s "$folder/tables.txt"
  test -s "$folder/vardhall.dump"
  test -s "$folder/dtrack.dump"
  kubectl --namespace vardhall rollout status statefulset/vardhall-postgresql --timeout 5m
  for database in vardhall dtrack; do
    kubectl --namespace vardhall exec -i vardhall-postgresql-0 --container postgresql -- pg_restore --file /dev/null < "$folder/$database.dump"
  done
  kubectl --namespace vardhall scale statefulset,deployment --selector 'app.kubernetes.io/instance=vardhall,app.kubernetes.io/component in (hub, dependency-track)' --replicas 0
  kubectl --namespace vardhall wait --for=delete pod --selector 'app.kubernetes.io/instance=vardhall,app.kubernetes.io/component in (hub, dependency-track)' --timeout 3m
  for database in vardhall dtrack; do
    kubectl --namespace vardhall exec vardhall-postgresql-0 --container postgresql -- dropdb --force --if-exists $database
    kubectl --namespace vardhall exec vardhall-postgresql-0 --container postgresql -- createdb --owner $database $database
    kubectl --namespace vardhall exec -i vardhall-postgresql-0 --container postgresql -- pg_restore --exit-on-error --dbname $database < "$folder/$database.dump"
  done
  kubectl --namespace vardhall scale statefulset,deployment --selector 'app.kubernetes.io/instance=vardhall,app.kubernetes.io/component in (hub, dependency-track)' --replicas 1
  kubectl --namespace vardhall rollout restart deployment/vardhall-dependency-track-plugin
  echo "The data of $folder are back"
)
```

Without the last message, correct what failed, and run it again.

**When Vardhall has other Secrets now than in the backup,** the restored data do not fit them: the log of Dependency-Track says "KEK keyset mismatch", and its plugin does not start. After the restore, run the second block of commands under [Secrets](#secrets), with the names of the Secrets that Vardhall uses now.

This says whether an update changed the tables since a backup. The logs do not say it. The first line names the backup from before the update:

```bash
folder=vardhall-2026-01-31-0930
(
  set -e
  for database in vardhall dtrack; do
    kubectl --namespace vardhall exec vardhall-postgresql-0 --container postgresql -- psql --quiet --no-align --tuples-only --set ON_ERROR_STOP=1 --dbname $database \
      --command "SELECT query_to_xml(format('SELECT * FROM %s ORDER BY 1', oid::regclass), true, false, '') FROM pg_class WHERE relname IN ('__EFMigrationsHistory', 'flyway_schema_history', 'dex_schema_history') ORDER BY relname"
  done > tables-now.txt
  diff "$folder/tables.txt" tables-now.txt
  echo "The tables are the same"
)
```

`helm uninstall` keeps the volumes and the Secrets, and a new installation with the same name uses them again. **This deletes all data:**

```bash
kubectl --namespace vardhall delete persistentvolumeclaims data-vardhall-postgresql-0 vardhall-dependency-track
kubectl --namespace vardhall delete secrets vardhall-postgresql vardhall-dependency-track vardhall-plugin-key
```

## Network

Of the pods in the cluster, only the proxy reaches the hub, and only the hub reaches the plugins. The settings under `networkPolicies` say the rest:

| From | To |
| --- | --- |
| Hub | Plugins, PostgreSQL, DNS |
| Plugin for Dependency-Track | Dependency-Track, DNS |
| The three other plugins | Public addresses with HTTPS, DNS |
| Dependency-Track of the chart | PostgreSQL, public addresses with HTTPS, DNS |
| PostgreSQL of the chart | Nothing |

For your own PostgreSQL, that is port 5432 at every address. Better name its address in `networkPolicies.database`.

What the rules do not stop:

- The computer on which a pod runs always reaches it, and with most network plugins so do the pods with `hostNetwork` on it
- With `networkPolicies.enabled: false`, the whole cluster reaches the plugins, Dependency-Track and PostgreSQL, and can read what they say to each
  other. It is not encrypted. During the first installation, Dependency-Track has the password `admin` for about a minute, and then anyone in the
  cluster can sign in

**Check that your cluster enforces the rules,** because some network plugins ignore them. This has to end with a timeout, and not with `open`:

```bash
kubectl --namespace default run network-check --image busybox --restart Never --rm --stdin -- nc -zvw 5 vardhall-dependency-track-plugin.vardhall 8080
```

The proxy, or the controller of the Ingress, has to:

- Accept bodies of 30 MB. Many refuse them, and then large SBOMs cannot be uploaded
- Wait two minutes for an answer, because large uploads wait for each other
- Put the address of the client in `X-Forwarded-For`, and keep `Host`. When no other proxy is in front of it, let it replace the header and not
  add to it. Then nobody can choose an address
- Redirect or refuse plain HTTP, and send `Strict-Transport-Security`
- Limit the requests of each client

`proxyNetworks` are the addresses from which the proxy connects. The hub believes what they say about the client, so name as few as possible.
When the proxy runs in the cluster, these are the addresses of its pods, **and `networkPolicies.proxy` has to name it too.** Otherwise every pod in
that network reaches the hub, and can choose its own address for the limits of the sign-in.

Who goes through the proxy can still choose an address when the proxy sees one of `proxyNetworks` as the client, and only adds to the header. That
can be another pod, but also **a client from outside:** a Service of the type `LoadBalancer` or `NodePort` can
[replace its address](https://kubernetes.io/docs/tutorials/services/source-ip/) with the one of a node, and some network plugins then use an
address of the pod network. Do both against it:

- Set `externalTrafficPolicy: Local` on the Service of the controller, when your load balancer supports it. Otherwise many people can also share
  one limit
- Let the proxy replace the header, as above

A controller with `hostNetwork`, and the Ingress of Cilium itself, are no ordinary pods. They can need a policy of your own for the hub.

### When a name cannot be found

The rules allow DNS in the namespace `kube-system`, LocalDNS of AKS, and `169.254.20.10`, which NodeLocal DNSCache often has. Other clusters need
one of these. `networkPolicies.dns` replaces all three, so repeat the ones that you still need:

| Cluster | What it needs |
| --- | --- |
| NodeLocal DNSCache, with kube-proxy in the mode iptables | In addition, `ipBlock` with the address of the Service `kube-dns`, such as `10.96.0.10/32` |
| NodeLocal DNSCache with another address | In addition, `ipBlock` with that address |
| OpenShift | The namespace `openshift-dns`, and port 5353 |
| AKS with LocalDNS and Cilium 1.17 or later | A `CiliumNetworkPolicy` of your own that allows port 53 to the entity `host`, as [Microsoft shows](https://learn.microsoft.com/azure/aks/azure-cni-powered-by-cilium#is-aks-local-dns-supported-with-azure-cni-powered-by-cilium) |

## Size

Measured with the default settings on a computer with 4 processors, with 100 images of 400 packages each and 75,000 findings. Memory is what a part cannot give back. PostgreSQL also uses the rest of its limit to keep files in memory:

| | Without work | First load of the vulnerabilities | 100 uploads | Volume |
| --- | --- | --- | --- | --- |
| Hub | 420 MB, 0.01 processors | 70 MB | 110 MB, 0.06 processors | |
| Dependency-Track | 570 MB, 0.01 processors | 880 MB, 0.5 processors | 890 MB, 0.5 processors | 1 MB |
| PostgreSQL | 110 MB, 0.1 processors | 140 MB, 1 processor | 110 MB, 0.5 processors | 3.8 GB |
| Plugin for Dependency-Track | 210 MB | 20 MB | 40 MB, 0.06 processors | |
| Each other plugin | 30 MB | 30 MB | 30 MB | |

That was with the vulnerabilities of NuGet, npm and Ubuntu. Java, Python, Go, Debian and Alpine are loaded too since then, and make the first load about two minutes longer. On a test server with all of them, Dependency-Track used up to 2 GB in all during that load, also counting what it can give back.

The processors are the most of 15 seconds, but without work they are the average. Once an hour, PostgreSQL needs almost all 4 for about a minute.

## Good to know

- **Whoever may run commands in the pod of the hub can become an administrator** of Vardhall
- **There is never a second hub,** so Vardhall is away for a moment during each update. **Never delete its pod with `--force`:** then two can
  run at the same time. The same goes for PostgreSQL. Kubernetes does not replace a hub on a computer that does not answer anymore, because it could still run there.
  Make sure that the computer is off, then delete its node: `kubectl delete node <name>`
- When the hub still has the old error after you corrected an update, delete its pod: `kubectl --namespace vardhall delete pod vardhall-hub-0`.
  Some versions of Kubernetes do not do that by themselves
- A proxy between Vardhall and the internet that needs an address of its own (`HTTPS_PROXY`) is not supported yet
- The namespace can enforce the Pod Security Standard "restricted"
- PostgreSQL runs once, and Vardhall waits while its computer restarts. For more, use your own
- **For another major version of PostgreSQL,** make a backup, uninstall, delete the volume `data-vardhall-postgresql-0`, install with the new
  `postgresql.image`, and restore. It refuses to start with the volume of another major version
- **For more space,** when your storage supports it:
  - Dependency-Track: change only `dependencyTrack.storage.size`, and run `helm upgrade`. When somebody made the claim larger by hand, `helm upgrade`
    fails until the setting has the same size
  - PostgreSQL: change only the claim, with `kubectl --namespace vardhall edit persistentvolumeclaim data-vardhall-postgresql-0`. Kubernetes refuses a
    change of `postgresql.storage` after the installation
- **To go back to an older Dependency-Track after an update changed its tables, you need the [backup](#backup-and-restore)** from before. The old one does not
  know the new tables. The [backup](#backup-and-restore) section also says how to see whether they changed
- After a change of a Secret, restart everything. This restarts every installation in the namespace:

  ```bash
  kubectl --namespace vardhall rollout restart statefulset,deployment --selector app.kubernetes.io/name=vardhall
  ```
