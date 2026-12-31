# Vardhall on Kubernetes

Installs the hub of [Vardhall](https://github.com/yextly/vardhall) and its four plugins. **It is not published yet,** so these commands need the source. PostgreSQL and Dependency-Track are your own.

## Before

1. Make an empty PostgreSQL database, and an account that owns it
2. Install [Dependency-Track](https://dependencytrack.org) 5.1 or later, without an address outside
3. Run [`vardhall configure`](../../docs/wiki/Commands.md#configure) on it, **before anything is uploaded**
4. Make the Secrets. The key of Dependency-Track is another one than for `configure`, with [these permissions](../../docs/wiki/Plugins.md#the-plugin-for-dependency-track):

   ```bash
   kubectl create namespace vardhall
   kubectl --namespace vardhall create secret generic vardhall-postgresql --from-file=connection
   kubectl --namespace vardhall create secret generic vardhall-dependency-track --from-file=reading-key
   openssl rand -hex 32 | kubectl --namespace vardhall create secret generic vardhall-plugins --from-file=plugin-key=/dev/stdin
   ```

   The file `connection` has one line, such as `Host=postgresql.example.com;Database=vardhall;Username=vardhall;Password=...;SSL Mode=VerifyFull;Maximum Pool Size=50`. Delete the two files after that

## Install

```yaml
# values.yaml
host: vardhall.example.com
proxyNetworks: [192.0.2.0/24]
postgresql:
  existingSecret: vardhall-postgresql
dependencyTrack:
  address: http://dependency-track-api-server.dependency-track:8080
  existingSecret: vardhall-dependency-track
pluginKey:
  existingSecret: vardhall-plugins
image:
  tag: 0.2.0
```

```bash
helm install vardhall charts/vardhall --namespace vardhall --values values.yaml
```

[values.yaml](values.yaml) explains all settings. For the first sign-in, or when nobody can sign in anymore, this prints a link that works once, for 15 minutes:

```bash
kubectl --namespace vardhall exec vardhall-hub-0 --container hub -- dotnet vardhall-hub.dll recover --account admin
```

The log of the setup names a file with a first password. Ignore it: nobody can read that file here.

- **Only the hub is for others,** through a proxy that speaks HTTPS. This version has no Ingress and no network rules yet, so
  [limit yourself who reaches the plugins](../../docs/wiki/Install.md#before-others-can-reach-it)
- **Whoever may run commands in the pod of the hub can become an administrator** of Vardhall
- **There is never a second hub,** so Vardhall is away for a moment during each update. **Never delete its pod with `--force`:** then two can
  run at the same time. Kubernetes does not replace a hub on a computer that does not answer anymore, because it could still run there.
  Make sure that the computer is off, then delete its node: `kubectl delete node <name>`
- When the hub still has the old error after you corrected an update, delete its pod: `kubectl --namespace vardhall delete pod vardhall-hub-0`.
  Some versions of Kubernetes do not do that by themselves
- A proxy between Vardhall and the internet that needs an address of its own (`HTTPS_PROXY`) is not supported yet
- The namespace can enforce the Pod Security Standard "restricted"
- After a change of a Secret, restart the hub and all plugins. This restarts every installation in the namespace:

  ```bash
  kubectl --namespace vardhall rollout restart statefulset,deployment --selector app.kubernetes.io/name=vardhall
  ```
