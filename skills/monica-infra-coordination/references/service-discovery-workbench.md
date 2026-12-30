# Service discovery workbench

Grant `ServiceDiscovery.View` for the scoped registry and endpoint discovery facades, their pages and registry reads. This read is sensitive because the evidence includes instance metadata and target addresses. Refreshing the declared target inventory uses the same permission. Leader actions require `ServiceDiscovery.Manage`. Confirmation initially focuses Cancel. Navigation cancels an outstanding decision. Manual mode disables both commands.

Hosts reference `Monica.ServiceDiscovery.UI` for either workbench. Headless membership and endpoint clients reference `Monica.ServiceDiscovery`.

`monica.AddServiceDiscoveryUI()` adds the full workspace. `monica.AddServiceEndpointDiscoveryUI()` adds only `/discovery/endpoints` without requiring a membership store. Both use Console with optional `AddUIShell()`. Configure the underlying role, storage, or endpoints in [service discovery](service-discovery.md), and enforce host access via `$monica-infra-ui` (`references/shell-and-access.md`).

## Workspaces and routes

Build host shortcuts from `Monica.UI.Routing`. For the full registry use `WorkbenchRoutes.Discovery`. For an endpoint-only registration use `WorkbenchRoutes.DiscoveryEndpoints` so the shortcut targets a registered page.

| Route | Purpose |
| --- | --- |
| `/discovery` | Registry roster, heartbeat horizon, deployment with `?view=atlas` and optional replica diagnostics with `?view=replicas`. |
| `/discovery/dependencies` | Compiled domain and role dependency graph and coupling matrix with filters for remote calls and `ActiveOwner` placement. |
| `/discovery/domains` | Subdomain directory, single-host vs shared coverage, and external callers. |
| `/discovery/host` | Local host identity, registration, election status, and provider lease side-by-side. |
| `/discovery/endpoints` | Outbound endpoint resolution diagnostics and bounded HTTP header-stage samples. |

Search uses `MoQuerySearch` with URL replacement after composition and a short pause. Filtering and sorting preserve other query parameters. Discovery checks the exact `/runtime/roles` template before offering a Role Health link. The local host must register the Health Check UI and the caller must have `HealthCheck.View`.

Arrow keys and Home/End navigate the heartbeat horizon, dependency matrix, subdomain directory and endpoint targets. The discovery document loads the grid keyboard module once. Its custom element attaches local listeners when the workbench mounts and removes them when it leaves the document.

## Replica diagnostics

[Enable the feature](service-discovery.md#share-runtime-evidence-across-replicas) and grant `ServiceDiscovery.View` plus `ObservableInstance.View`. Role reports and probe results also require `HealthCheck.View`, including direct links and exports. Placement remains visible.

- Open `/discovery?view=replicas&app=orders`. Inspect one registration with `inspect=orders&instance=worker-1`. Browser observations of disappearing registrations are separate from retained runs.
- Compare coverage with `lens=role&role=fulfilment`. The local snapshot replaces only its matching heartbeat. Deployment shows the worst report, preferring local evidence on ties. Missing reports differ from zero observations.
- Use `lens=resource&resource=DataChannel%3Aorders` to compare both delivery directions by logical key. Duplicate keys within a replica are ambiguous. Counters reset on resource replacement.
- Request `lens=history` or open a frozen snapshot with `run=<full RunId>`. A reused instance ID can link to the newer run. Exit causes remain unknown. Historical overlays never enter current totals.
- Heartbeat age uses the sender’s policy. Summary and probe freshness have separate thresholds of one and five minutes. Only a recorded response can show HTTP 503.

## Reading workbench evidence accurately

- Deployment identifies assigned roles and call destinations. Resource health is a separate passive observation. An absent reading means unobserved. A degraded or unhealthy resource does not reassign a role or block unrelated calls. Inspect the latest explicit ready probe separately.

- Opening a service with `?inspect=<appId>` freezes a detached snapshot. Reopen the inspector to see later updates.
- `Running` reflects unexpired registrations. Check HTTP readiness separately. `Offline` marks predefined services with no active registration.
- A registration's `IsLeader` badge is heartbeat-reported and can lag the authoritative `service-discovery:<AppId>` lease shown on Current Host. Resignation stops local renewal. Force-delete revokes the **current** application lease, even if its holder changed after capture.
- The compiled call ledger searches by operation ID and shows the full identifier in the call evidence. `ActiveOwner` calls require the owning role to be active. The graph uses compiled declarations and observed placement. Request-time authority policy can change the destination.
- HTTP observations end at response headers and omit credentials, paths, queries and bodies. A 2xx response alone cannot establish business completion.
- Use `ModuleServiceDiscoveryUIOption.DisplayMetadataKeys` to surface custom metadata in the roster. Reserved `LISTENING_ADDRESS` and `K8S_LISTENING_ADDRESSES` values display only HTTP(S) addresses without user information.
- `DisableListeningAddressDisplay` defaults to false. Enable it to hide those two keys throughout the workbench, including inspector copy actions. Authorized facades retain full metadata. Configure `IncludeListeningAddresses` and `MetadataEnvironmentVariables` on each publisher to control registration.
