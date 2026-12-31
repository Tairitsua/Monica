# Service discovery

Instance registration/election and outbound endpoint discovery are independent modules inside `Monica.ServiceDiscovery`. Membership requires a state store; outbound endpoint resolution does not.

## Register membership and storage

Select role and storage inside `builder.AddMonica(...)`:

```csharp
builder.AddMonica(monica =>
{
    monica.AddServiceDiscovery()
        .AsStandalone()
        .UseMemoryStorage();
});
```

- **Roles:** defaults to `Worker` (registers instance only); `AsRegistry()` owns registry/election duties; `AsStandalone()` combines both.
- **Storage (mandatory):** `UseMemoryStorage()` is single-process only; `UseDistributedStorage()` requires a distributed provider on `ModuleStateStore`; `UseExternalKeyedStorage(key)` requires a keyed `IStateStore` under that exact key (see [state stores](state-stores.md)).
- **Key options:** `IncludeListeningAddresses` defaults to `true`, `SkipRegistrationWait` to `false`, `RegistrationWaitTimeout` to 5 min, and `ElectionConfig.HeartbeatPeriodSeconds` to 15 s.
- **Heartbeat retries.** Service discovery registers its own Polly pipeline, `"service-discovery"`. A failed heartbeat gets up to five retries with exponential backoff and jitter starting at two seconds. The next heartbeat period still runs after exhaustion.
- **Manual mode (`Application:AutonomousWork = false`):** retains registry queries and catalog reads, but skips registration, heartbeats, election, and lease mutations (`IServiceRegistrationCoordinator.IsRegistered` stays `false`). Use `IServiceRegistrationCoordinator.WaitForRegistrationAsync` to wait for membership. It returns `false` immediately in Manual mode.
- **Queries:** Inject `ServiceDiscoveryFacade` and check `Result<T>`. Use `GetServicesStatusAsync` for live registrations, `CaptureServicesAsync` to include predefined services, `CaptureDomainsAsync` for the catalog and `GetDomainDetailAsync` for one domain. For the companion UI, see [service discovery workbench](service-discovery-workbench.md).

## Share runtime evidence across replicas

Enable on publishers and readers sharing a discovery store and `Deployment:Scope`. For separate processes select [distributed storage and a lease authority](#leadership-authority-and-lifetime).

```csharp
builder.AddMonica(monica =>
{
    monica.AddServiceDiscovery().UseMemoryStorage().UseReplicaDiagnostics();
    monica.AddServiceDiscoveryUI(); // Operator host only
});
```

Off by default. `UseReplicaDiagnostics()` includes `AddObservableInstance()` without exception retention. Register `AddHealthCheck()` on the reader for [health access](service-discovery-workbench.md#replica-diagnostics). Manual hosts only read.

Each host lifetime gets a new `RunId`. Successful heartbeats schedule a passive snapshot. The writer coalesces pending requests independently of registration and election. Subsequent heartbeats report outcomes in `Diagnostics.Publication`.

The store retains one snapshot per scope, application and run for 30 minutes after writing. Limits are 128 resources, 64 roles and 64 checks, prioritizing failures. Check `Truncated`. Use non-sensitive identifiers and restrict store access. Reasons, registration metadata, exception text and payloads stay local.

Call `ReplicaDiagnosticsFacade.ReadAsync(appId, runIds, cancellationToken: token)` with full IDs. Verify `InstanceId` before attributing evidence. Distinguish failed reads from empty results. Reserve `includeHistory: true` for explicit requests. It fetches up to 64 additional records, but `ScanKeysAsync` can enumerate every matching key.

## Leadership authority and lifetime

Election uses `IExclusiveLeaseStore` and `LeaseCoordinator` rather than StateStore ETags. Distributed and external storage require `.UseLeaderLeaseStore(serviceKey, scope)` (see [lease provider selection](leases.md#provider-selection-and-redis)); memory storage defaults to an in-process lease store.

- **Role & defaults:** lease role is `service-discovery:<AppId>` (`LeaderTTL` 31 s, independent renewal every `LeaderTTL / 3`, `Election.LeaseStandbyInterval` 5 s, `LeaseOperationTimeout` 5 s strictly below `LeaderTTL / 3`). `Worker` hosts never acquire leadership; heartbeat failure stops participation.
- **`ILeaderElectionService.CurrentLease` & `CoordinatedLeaderService`:** `CurrentTermId` changes on every reacquisition. `CoordinatedLeaderService` binds initialization and background loops to the term token, draining cleanup before starting a new term. If initialization/work throws, it retries within the same valid term after `LeaseStandbyInterval` (keep initialization repeatable); a cleanup exception faults the worker until restart.
- **Resignation & failover:** normal shutdown stops renewal and lets the grant expire; administrative force-delete uses `ILeaseAdministration`. Redis failover can briefly allow overlapping leaders—keep external side effects idempotent.

## Address and environment metadata

- **Domains & catalog:** Registration reports `RoleIds` and `DomainNames` from active roles under `AddApplicationModel()`. A standalone host reports its configured `DomainName` in the same list, or an empty list when unset. Service membership combines domain IDs across replicas using ordinal comparison. Domain labels come from Core's [domain catalog](../../monica-infra-hosting/references/domain-catalog.md) and predefined services from `Deployment:Applications` plus `ModuleServiceDiscoveryOption.PredefinedServices` (unique AppIds).
- **Environment variables & Kubernetes NodePort:** add environment variable names to `ModuleServiceDiscoveryOption.MetadataEnvironmentVariables` (re-evaluated on every full registration/heartbeat). For Kubernetes NodePort publication (`K8S_LISTENING_ADDRESSES`), add the key to both `MetadataEnvironmentVariables` and `ModuleServiceDiscoveryUIOption.DisplayMetadataKeys`; see `$monica-infra-devops` (`references/k8s-workspace.md#publish-the-current-services-nodeport-addresses`).

## Captured diagnostics and provider reads

Hosts can publish `discovery_capture_services` and `discovery_read` as framework tools. The latter also checks instance access. The `discovery.replicas` destination takes an app ID, optional role, run ID and tab. Keep the original run ID when a successor appears.

`CaptureServicesAsync`, `CaptureDomainsAsync`, `CaptureTopologyAsync`, and `CaptureCurrentInstanceAsync` return detached `Result<T>` snapshots. A failed provider read returns an error. Only the UI circuit tracks disappearances between successful captures.

- Unexpired `reg:{AppId}:{InstanceId}` entries map to `Running` (presence only, **not** a health probe); predefined services without registrations report `Offline`.
- `CaptureTopologyAsync()` projects [static contract calls](../../monica-infra-hosting/references/application-model.md#compiled-api-dependency-evidence) between domain and role assemblies by operation ID. Local availability means an execution binding is packaged. Placement, binding availability and request authority determine the call path. Role health never changes placement or closes admission. Consult the operation manifest for calls originating in a host or shared infrastructure assembly.
- A registration's `IsLeader` flag is heartbeat-reported and can lag the authoritative `service-discovery:<AppId>` lease. Force-delete removes only the leader key, not registrations or processes.

For an external monitor, chain `UseManagementApi()` on the service discovery registration. `GET /registry/leader-status` and `GET /registry/services` require `ServiceDiscovery.View`. Leader release and election configuration stay in the facade.

## Outbound endpoint discovery

Register `AddServiceEndpointDiscovery(...)` (`Microsoft.Extensions.ServiceDiscovery`) and attach `.AddMonicaServiceDiscovery()` once on participating `IHttpClientBuilder`s (no state store, registration, or retries added):

```csharp
builder.AddMonica(monica =>
{
    monica.AddServiceEndpointDiscovery(options =>
        options.Targets.Add(new("primary", "orders", new Uri("https://orders-primary"))));
    monica.AddServiceEndpointDiscoveryUI(); // Endpoint page only; no membership store.
});
builder.Services.AddHttpClient("orders", client =>
    client.BaseAddress = new Uri("https://orders-primary"))
    .AddMonicaServiceDiscovery()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
```

- Supply addresses in host configuration under `Services` (e.g., `Services:orders-primary:https:0=https://orders.example/gateway`).
- `EnablePassThrough` defaults to `false` (unconfigured services fail resolution); opt in only for intentional DNS pass-through. Declared `Targets` (max 256) are diagnostic/UI targets only and do not alter routing.
- `ServiceEndpointDiscoveryFacade.CaptureAsync()` / `RefreshAsync()` resolves declared targets (5 s per target, 30 s total) without sending business requests. HTTP call observations end at response headers (max 200 samples / 15 min per target by default) and do not prove full Invocation completion; see [API invocation](../../monica-infra-execution/references/invocation.md).
- Meter `Monica.ServiceDiscovery` emits `monica.discovery.resolve.duration` and `monica.discovery.http.duration`.
