# Kubernetes

A Helm chart installs the hub and all plugins, with a PostgreSQL and a Dependency-Track that are only for them. **It is a preview:** try the update and the restore before you rely on it. The release notes name each version. **Releases up to 0.2.0 do not have the chart.** For the state of the source, use the folder `charts/vardhall` in place of the address and the version.

The [README of the chart](../../charts/vardhall/README.md) has the rest: Secrets, network rules, your own PostgreSQL or Dependency-Track, backup and restore, and the size.

It needs Helm 4, or Helm 3.14 or later, a proxy or Ingress that speaks HTTPS, and a cluster that enforces network rules.

## Install

Choose a version from the [releases](https://github.com/yextly/vardhall/releases). The chart, the images and the command `vardhall` have the same one. `helm show values` prints all settings:

```bash
VERSION=1.2.3
helm show values oci://ghcr.io/yextly/charts/vardhall --version $VERSION
kubectl create namespace vardhall
helm install vardhall oci://ghcr.io/yextly/charts/vardhall --version $VERSION --namespace vardhall --values values.yaml --wait --timeout 15m
```

The file `values.yaml` needs at least the host and the network of the proxy. The README of the chart has [an example with an Ingress](../../charts/vardhall/README.md#install), and the first sign-in.

## Verify the chart

The [GitHub CLI](https://cli.github.com) proves that the release workflow of this repository made the file. Sign in once with `gh auth login`. The last command installs exactly the file that was checked:

```bash
helm pull oci://ghcr.io/yextly/charts/vardhall --version $VERSION
gh attestation verify vardhall-$VERSION.tgz --repo yextly/vardhall --signer-workflow yextly/vardhall/.github/workflows/release.yaml
helm install vardhall vardhall-$VERSION.tgz --namespace vardhall --values values.yaml --wait --timeout 15m
```

## Update

1. Read the release notes of all versions in between
2. **Make a [backup](../../charts/vardhall/README.md#backup-and-restore).** It is the only way back when the update changes the tables
3. Change only the version:

   ```bash
   helm upgrade vardhall oci://ghcr.io/yextly/charts/vardhall --version $VERSION --namespace vardhall --reset-then-reuse-values --wait --timeout 15m
   ```

   `--reset-then-reuse-values`, which Helm has since 3.14, keeps your settings and takes the new defaults for the others. **Do not use `--reuse-values`:** it also keeps the old defaults, so new settings are missing. When you have your `values.yaml`, `--values values.yaml` does the same as the first one
4. Update the command `vardhall` in your pipelines

Vardhall is away for a moment. An update that also has a new Dependency-Track can take longer, because the tables change before it starts.

## Go back

`helm rollback` brings back the old programs and settings, but **not the old tables.** An old version does not know the tables of a newer one, and its hub refuses to start with them.

The tables change before the new programs start. So **also an update that never started can have changed them.** The [README of the chart](../../charts/vardhall/README.md#backup-and-restore) has a command that compares them with the backup from before the update.

- **It says "The tables are the same":** `helm rollback vardhall --namespace vardhall --wait --timeout 15m`
- **It shows a difference, or you are not sure:** use that command without `--wait`, and then restore the backup from before the update, as the README says. What was uploaded or decided since then is lost

Kubernetes can refuse a rollback to a smaller `dependencyTrack.storage.size`, because a volume cannot shrink. Then use `helm upgrade` with the old version and the size of now.

## Uninstall

```bash
helm uninstall vardhall --namespace vardhall
```

The volumes and the Secrets stay, and an installation with the same name uses them again. The README of the chart says [how to delete them](../../charts/vardhall/README.md#backup-and-restore).

## Argo CD

It only renders the chart, so it cannot keep random values. **Make the three [Secrets](../../charts/vardhall/README.md#secrets) before,** and name them:

```yaml
apiVersion: argoproj.io/v1alpha1
kind: Application
metadata:
  name: vardhall
  namespace: argocd
spec:
  project: default
  source:
    repoURL: ghcr.io/yextly/charts    # without oci://
    chart: vardhall
    targetRevision: 1.2.3
    helm:
      valuesObject:
        host: vardhall.example.com
        proxyNetworks: [192.0.2.0/24]
        postgresql: { existingSecret: my-postgresql }
        dependencyTrack: { existingSecret: my-dependency-track }
        pluginKey: { existingSecret: my-plugin-key }
  destination:
    server: https://kubernetes.default.svc
    namespace: vardhall
```

The chart tells Argo CD never to delete the two volumes, neither when you switch a part off nor with the application. Argo CD can then show that they should be pruned.

**Turn the automatic sync off before you restore a backup,** and on again after it. With `selfHeal`, it starts Vardhall in the middle, on databases that are not complete.

To go back to an older version, without `helm rollback`:

1. Turn the automatic sync off
2. Put the old version in `targetRevision`
3. Sync by hand
4. When the tables differ, or you are not sure, restore the backup from before the update
5. Turn the automatic sync on

## Flux

It installs with Helm itself, so Secrets that the chart makes work too. Your own ones are better when the cluster has to be made again from Git:

```yaml
apiVersion: source.toolkit.fluxcd.io/v1
kind: OCIRepository
metadata:
  name: vardhall
  namespace: vardhall
spec:
  interval: 1h
  url: oci://ghcr.io/yextly/charts/vardhall
  layerSelector:
    mediaType: application/vnd.cncf.helm.chart.content.v1.tar+gzip
    operation: copy
  ref:
    tag: 1.2.3
---
apiVersion: helm.toolkit.fluxcd.io/v2
kind: HelmRelease
metadata:
  name: vardhall
  namespace: vardhall
spec:
  interval: 1h
  timeout: 15m
  chartRef:
    kind: OCIRepository
    name: vardhall
  values:
    host: vardhall.example.com
    proxyNetworks: [192.0.2.0/24]
    postgresql: { existingSecret: my-postgresql }
    dependencyTrack: { existingSecret: my-dependency-track }
    pluginKey: { existingSecret: my-plugin-key }
```

Do not let it go back by itself after a failed update, for the reason in "Go back". Without `upgrade.remediation`, it does not.

**Suspend the `HelmRelease` before you restore a backup,** and resume it after it. To go back to an older version:

1. Suspend the `HelmRelease`
2. Put the old version in `ref.tag` of the `OCIRepository`. Otherwise Flux installs the new one again in the last step
3. Use `helm rollback`, and restore the backup when the tables differ or you are not sure, as in "Go back"
4. When the `OCIRepository` has the old version, resume the `HelmRelease`
