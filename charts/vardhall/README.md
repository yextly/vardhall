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
   # The certificate for the Ingress
   kubectl --namespace vardhall create secret tls vardhall-tls --cert vardhall.crt --key vardhall.key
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
networkPolicies:
  # Where the controller of the Ingress runs
  proxy: [{ namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: nginx-ingress } } }]
  dependencyTrack:
    - to: [{ namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: dependency-track } } }]
      ports: [{ port: 8080 }]
ingress:
  enabled: true
  className: nginx
  # These two are for the controller of F5. Others have settings of their own
  annotations:
    nginx.org/client-max-body-size: 30m
    nginx.org/proxy-read-timeout: 120s
  tlsSecret: vardhall-tls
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

## Network

Of the pods in the cluster, only the proxy reaches the hub, and only the hub reaches the plugins. The settings under `networkPolicies` say the rest:

| From | To |
| --- | --- |
| Hub | Plugins, DNS, and port 5432 at every address. Better name the address of PostgreSQL in `networkPolicies.database` |
| Plugin for Dependency-Track | Dependency-Track, DNS |
| The three other plugins | Public addresses with HTTPS, DNS |

What the rules do not stop:

- The computer on which a pod runs always reaches it, and with most network plugins so do the pods with `hostNetwork` on it
- With `networkPolicies.enabled: false`, the whole cluster reaches the plugins, and can read what they and the hub say to each other. It is not
  encrypted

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

## Good to know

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
