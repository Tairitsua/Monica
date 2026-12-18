# K8S operations

Reference `Monica.DevOps` for remote kubectl operations and `Monica.DevOps.UI` for the Console workbench. Supply the execution node and SSH account from host configuration and the password from a secret source.

```csharp
builder.AddMonica(monica =>
{
    monica.AddK8S(options =>
    {
        options.RuntimeConfig.ExecutionNode = executionNode;
        options.RuntimeConfig.UserName = sshUser;
        options.RuntimeConfig.Password = sshPassword;
        options.RuntimeConfig.NamespaceScope = ["application"];
        options.RuntimeConfig.SensitiveOperationNameRestrictions = ["application-"];
    });
    monica.AddK8SUI();
});
```

Complete the web host with `app.UseMonica()` and `app.MapMonica()`. Shared navigation through `AddUIShell()` is optional.

## Inventory and runtime configuration

`UIK8SPage` owns `/ui/k8s`, `/ui/k8s/pods` and `/ui/k8s/runtime-config`. All three require `K8S.View`. The scoped `K8SFacade` enforces permissions even without the UI.

| Permission | Operations |
| --- | --- |
| `K8S.View` | Inspect resources, logs, connection summaries and operation previews. |
| `K8S.ManageConfig` | Update the process-wide runtime configuration. |
| `K8S.Operate` | Execute restarts and scaling. |

The provider runs kubectl over SSH with password authentication. Host defaults are port 22, a 30-second timeout for connections and commands, and executable `kubectl`. A blank user name resolves to `root`. `ResolvedExecutionNode` chooses the explicit node, first master or first worker in order. Node lists supply fallback addresses only.

Use `GetRuntimeConfigAsync()` and `SaveRuntimeConfigAsync(update)` on the facade. `K8SRuntimeConfigInfo` reports password presence through `HasPassword` and omits the secret. Submit all nonsecret settings in `K8SRuntimeConfigUpdate`. A blank or missing password preserves the current one. Either supply a replacement or set `ClearPassword`. Combining both fails. Saving affects all sessions without testing SSH. Restart restores startup settings.

An empty `NamespaceScope` permits all discovered namespaces. An empty `SensitiveOperationNameRestrictions` permits all target names. Otherwise a name must contain at least one configured keyword, ignoring case. SSH and Kubernetes permissions still apply.

## Preview, execution and outcomes

- Check the namespace and capture time. Inventory reads resources sequentially. A failed refresh retains the last complete capture. A draft preview uses that prior evidence, and a missing namespace blocks mutations.
- Namespace operations start from Services and deduplicate their backing workloads. Direct workload selection can include orphans. DaemonSets support restart only. Service selectors and same-name fallback show associations without establishing connectivity or readiness.
- Review eligible and ignored targets, reasons and arguments. Each call uses one configuration snapshot. Execution checks configuration and targets again. The facade reports `K8SOperationException` as `BadRequest`. Preserve the localized reason.
- Scale-down records desired replicas in `monica.devops/previous-replicas` before scaling to zero. Scale-up restores a positive recorded count or one and never reduces a higher count.
- Check `K8SRestartResult` or `K8SScaleResult` for actual workloads and executed commands. Successful commands do not prove rollout completion. Annotation and workload commands can succeed individually before a later failure. SSH can outlast cancellation. Inspect current resources before retrying. A failed refresh after success leaves the command outcome unchanged.

## Publish the current Service's NodePort addresses

For a host inside Kubernetes, set `monica.AddK8S(options => options.NodePortAddresses.Enabled = true)` in the callback. This optional background initializer needs neither SSH nor the UI. Configure these `NodePortAddresses` settings to change the variable names.

| Setting | Default variable | Purpose |
| --- | --- | --- |
| `ServiceNameEnvironmentVariable` | `K8S_SERVICE_NAME` | Exact Service name |
| `BaseAddressEnvironmentVariable` | `K8S_HOST_IP` | Externally reachable host or IP |
| `ListeningAddressesEnvironmentVariable` | `K8S_LISTENING_ADDRESSES` | Published process variable |

Grant the Pod's actual ServiceAccount `get` access to the named Service in its namespace. Check `KUBERNETES_SERVICE_HOST`, `KUBERNETES_SERVICE_PORT_HTTPS` and the mounted token, CA and namespace under `/var/run/secrets/kubernetes.io/serviceaccount/`. A missing namespace file selects `default`.

The initializer makes one attempt without blocking startup. A NodePort Service yields semicolon-separated `http://{baseAddress}:{nodePort}` addresses in port order. An empty ports array clears the variable. Missing settings, read failures, malformed results, unsupported Service types or cancellation preserve the previous value.

Verify publication with an initially unset output variable. Kestrel bindings stay unchanged. Service discovery can register earlier and collect the addresses on a later heartbeat. See [address metadata](../../monica-infra-coordination/references/service-discovery.md#address-and-environment-metadata) for registration and display settings.
