# K8S operations

The runtime registration ships in `Monica.DevOps`. A host that installs this workbench also references `Monica.DevOps.UI`.

Use the K8S workspace to inspect namespaces and resources, review concrete restart or replica plans, and execute them through the host's configured remote kubectl connection.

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

`executionNode`, `sshUser` and `sshPassword` are host-supplied settings. Obtain credentials through the host's secret configuration. `AddK8SUI()` requires K8S, Localization and Console. `AddUIShell()` is optional. Complete the host with `UseMonica()` and `MapMonica()`. See `$monica-infra-ui` (`references/shell-and-access.md`). The three routes share `UIK8SPage` and require `K8S.View` before rendering. Additional host policy for this component also governs runtime configuration. A hidden navigation entry cannot replace facade permissions.

The operations provider is `SshRemoteKubectlProvider`. It connects by SSH password authentication and runs kubectl on `ResolvedExecutionNode`; it does not use a browser-side Kubernetes client. `ModuleK8SOption` defaults to SSH port `22`, command and connection timeout `30` seconds, and executable text `kubectl`. These provider options are host registration settings, not fields in the runtime editor. The configured master and worker addresses are metadata and execution-node fallbacks, not discovered topology or health evidence.

## Publish the current Service's NodePort addresses

For a host running inside Kubernetes, opt in to publishing its Service's external NodePort addresses to a process environment variable:

```csharp
builder.AddMonica(monica =>
{
    monica.AddK8S(options => options.NodePortAddresses.Enabled = true);
});
```

`ModuleK8SOption.NodePortAddresses` is a `K8SNodePortAddressOptions` value with these defaults:

| Option | Default | Purpose |
| --- | --- | --- |
| `Enabled` | `false` | Starts one background initialization attempt when the host starts. |
| `ServiceNameEnvironmentVariable` | `K8S_SERVICE_NAME` | Contains the exact name of this application's Kubernetes Service. |
| `BaseAddressEnvironmentVariable` | `K8S_HOST_IP` | Contains the externally reachable host or IP combined with each NodePort. |
| `ListeningAddressesEnvironmentVariable` | `K8S_LISTENING_ADDRESSES` | Receives the semicolon-separated result. |

Supply the Service name and base-address environment variables in the workload. Initialization reads `KUBERNETES_SERVICE_HOST` and `KUBERNETES_SERVICE_PORT_HTTPS`, the mounted ServiceAccount token and CA certificate, and the namespace file under `/var/run/secrets/kubernetes.io/serviceaccount/`; the namespace falls back to `default` when its file is absent. The reader trims the token before setting the Bearer header so trailing whitespace in the mounted file does not invalidate the request. The Pod's actual ServiceAccount must already have `get` permission for the target Service in that namespace. Check the account selected by the workload against the RBAC binding; a binding for `default` does not grant access to a custom ServiceAccount. Migrating an initializer that already reads this same Service needs no additional Kubernetes permission.

This capability calls the Kubernetes API directly with the workload's ServiceAccount. It uses neither SSH credentials nor the runtime editor's connection settings and does not require `AddK8SUI()` or service discovery. The result contains `http://{baseAddress}:{nodePort}` for each port of a `NodePort` Service, in returned order, joined with `;`. A successful attempt replaces the configured output environment variable. A present but empty `ports` array is a successful empty result: publication clears the output environment variable, preserving the previous initializer's behavior.

Missing settings, inaccessible files, request failures, unsupported Service types, or malformed responses leave the previous output value intact. These failures are logged; a response missing `spec`, `type`, or `ports` is ignored without publication. Initialization runs once and does not track later Service changes.

The host starts the initializer as a one-shot `BackgroundService` and does not wait for the Kubernetes query before continuing startup. Shutdown cancels an in-flight query, and a canceled result is not published. There is no publication-order guarantee relative to other hosted services: service discovery may register before the output is available and picks it up on a later heartbeat under its [address metadata contract](../../monica-infra-coordination/references/service-discovery.md#address-and-environment-metadata). Publication changes address metadata without changing Kestrel bindings, `IServerAddressesFeature`, or the system-information page's captured listening endpoints.

When moving an existing application initializer into `AddK8S`, map its existing enabled value and all three environment-variable names to `NodePortAddresses`; do not replace application defaults with the module's opt-in default. Keep any existing service-discovery metadata and display allow lists under that contract.

For cluster acceptance, start without a prefilled output environment variable: preserving a previous value after failure must not be mistaken for a successful query. Verify that the expected NodePort addresses appear, then observe `LastHeartbeatTime` advance and confirm that the registration still contains the address metadata. Reader replacements in automated tests do not verify the cluster's mounted credentials, network access, or RBAC.

## Inventory and runtime configuration

Inventory views load their keyboard and mixed-checkbox behavior with the document. The standalone runtime configuration view has no inventory listeners.

The three peer routes require `K8S.View` and share the deploy-time Clock timezone. Grant this sensitive host permission for cluster inspection, logs, operation previews and connection summaries. Runtime connection updates require `K8S.ManageConfig`. Restart and scale commands require `K8S.Operate`. The HTTP routes and scoped facade enforce these checks even when the workbench is absent.

- `/ui/k8s` shows namespace readiness and name guardrails, Service exposure composition, and rollout/start groups spanning at most two minutes. The atlas folds clean ready items by kind when a capture exceeds 20 workloads. Operators can expand groups during the visit. Exposure and wave controls filter the inventory.
- `/ui/k8s/pods` shows bound Pod evidence from the same capture. Placement tracks represent reported node names, with a separate hatched track for unscheduled Pods. On captures above 40 bound Pods, each node can aggregate healthy Pods while keeping alerts and restarting Pods visible. Use a node heading to filter the ledger. Phase, container readiness, restarts, reported controller and resolved workload are independent evidence.
- `/ui/k8s/runtime-config` edits a detached draft. Compare the Service and Namespace path, which matches Service names and deduplicates backing workloads, with the direct path, which matches workload names and can include orphan workloads. The preview applies both draft allowlists to the last complete capture in this circuit. It uses timestamped evidence from the prior read. A direct visit without that capture shows configured counts and chips, with namespace existence unobserved.

`UIK8SPage` owns the three exact routes. The route context follows authorized navigation and browser history with or without the shell. Nonsecret filters such as `ns`, `kind`, `q`, `exp`, `wave`, `node`, `pstate`, `sort`, `page` and `size` live in the URL. `sel` repeats for selected resource names within the current namespace and kind, including rows hidden by an active filter. The inventory revalidates names against the current capture. Clearing filters preserves the kind, sort, sidecar preference and selection. The sheet uses `inspect=Kind/name`, `pod` and `tab` deep links.

One inventory read captures Services, Deployments, StatefulSets, DaemonSets and their bound Pods using one detached runtime configuration. Kind changes and Pod placement project that same capture. Explicit refresh and a successful mutation reread the namespace. Kubernetes objects are read sequentially, and the timestamp marks read completion. On a failed refresh, the last complete capture keeps its original namespace and timestamp. A missing namespace locks mutations. Discovery distinguishes names observed on the cluster from absent configured names. The editor only applies that discovery evidence to its observed host and SSH account.

Service rows expose resolved workloads and their aggregate replicas, images and latest restart evidence. Multiple Services can refer to the same workload, which counts once in the namespace total. Pod restart counts describe observed container restarts and remain distinct from workload restart time. Service bindings come from selectors or the same-name fallback. The evidence does not establish Service connectivity or endpoint health.

The resource and Pod inspector is one `MoSideSheet` (see `$monica-ui-components`, `references/visual-components.md#modal-evidence-side-sheets`) with stationary tabs and operation footer. Selecting a related Pod drills into the same sheet. The Describe tab reads exact kubectl output on demand for the selected namespace and identity. A Pod may report a ReplicaSet owner while resolving to a Deployment. The sheet remembers the launcher on dismissal, handles Escape and backdrop, and drains its current detail read on retirement.

Runtime configuration saves to the process-wide `IK8SRuntimeConfigStore` for all sessions. Saving does not test SSH. Restart loads the original host configuration. Discard reloads the current value, and a failed reload retains edits.

`GET` and `PUT /k8s/runtime-config` and their `K8SFacade` methods return a `K8SRuntimeConfigInfo` snapshot with `hasPassword` and no password field. Submit all non-secret settings in `K8SRuntimeConfigUpdate`. A missing, null or blank password keeps the current value. A new password replaces it. Set `clearPassword` alone to remove it. Combining both changes rejects the write. The editor starts with a blank password field and can reveal only a newly typed password.

`K8SRuntimeConfig.ExecutionNode` is the explicit SSH address. A blank value persists as a blank override, so changes to the fallback pool take effect. Resolve the actual SSH address with `ResolvedExecutionNode`: explicit node, first master address, then first worker address. A custom provider reads this property for connection decisions. The address pools supply fallback connection metadata. Observed Pod placement comes from the inventory.

An empty namespace allowlist permits every discovered namespace. `SensitiveOperationNameRestrictions` matches an operation target against any keyword by case-insensitive substring. An empty list permits every target name. Kubernetes RBAC and SSH access still apply.

## Preview, execution and outcomes

Namespace actions are **Service-backed** regardless of the currently displayed kind: they discover Services, resolve their backing workloads and deduplicate shared workloads. They exclude orphan workloads. A selected workload action addresses the captured names of that kind directly, so an orphan can be eligible. DaemonSets support restart but not replica scaling.

The UI captures namespace, kind, names and operation before requesting a preview. Keep the returned requested, eligible and ignored targets, ignored reasons, workload identities and command arguments visible. The preview is advisory: a later execution captures the then-current runtime configuration and discovers and checks targets again. It does not bind the future connection or grant permission to execute.

Open `K8SOperationReviewDialog` with `MoDialogs.Open` and pass exactly one captured preview as `Restart` or `Scale`. An optional `ScopeName` localizes the scope. The confirmation label comes from the operation and workload count. The dialog initially focuses Cancel and omits the confirmation action if there is no eligible workload. Only a result with `Accepted: true` and `Value: true` allows the caller to request execution. The facade checks `K8S.Operate` when executing the command.

`K8SDescribeDialog` presents a captured `Details` value and can open `K8SPodDescribeDialog` for a selected Pod. Callers that own follow-up work await the session's `Retirement` after `Completion` to join any pending inspection. Closing a parent cancels its child and suppresses late responses.

Within each public read, preview or execution operation, the owning service captures one detached configuration snapshot and reuses it through discovery, planning and commands. A concurrent save cannot switch that call to another execution node or restriction set halfway through. Separate public calls capture separately. This consistency does not freeze Kubernetes resource state or make multiple commands atomic.

ScaleDown records the current desired replica count in `monica.devops/previous-replicas` before scaling to zero. ScaleUp restores a positive recorded count or falls back to one, and never reduces a workload already above the restoration target. Annotation and scale are separate commands; a later failure can follow an applied annotation or earlier successful workload command. The existing facade maps a `K8SOperationException` to `BadRequest`; preserve its localized reason rather than infer a different authorization status.

Display actual `K8SRestartResult` or `K8SScaleResult` evidence: `Namespace`, `ScopeName`, `ResourceType`, `AffectedTargets`, `Workloads`, `ExecutedCommands`, `IgnoredTargets` and `CompletedAtUtc`, including actual replica plans for scaling. **Commands completed** means those commands returned successfully. It does not establish controller convergence, Pod readiness or rollout completion. A failed execution does not return a complete partial-success receipt; inspect current resources before deciding to retry. Keep a subsequent refresh failure separate from the command outcome.

For a failed execution, the UI identifies the attempted operation and scope from its captured request, explicitly as attempted context. It does not replace that context with current controls or claim preview targets were affected. Successful scope and effect details remain the backend result's evidence.

The route owns its admitted reads, mutation callbacks and native inspectors. Retirement cancels where supported and drains the actual producers and registered dialog cleanup before releasing the owner. The synchronous SSH command inside the provider can outlive cancellation; a cancellation request alone is not completion evidence. Injected facades and services remain borrowed. Component authors should follow the async lifetime contract in `$monica-ui-development` (`references/blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime`).
