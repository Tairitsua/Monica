# Lease workbench

Reference `Monica.Locker.UI` and call `AddLockerUI()` to inspect grants at `/leases` with or without Shell. Bind [existing coordinator stores](leases.md) through `AddLeaseDiagnostics`. The UI neither starts coordinators nor provisions storage. `AddLocker()` is optional.

`/leases/locks` redirects to `/leases?section=locker` to inspect the selected `ILockProvider.Info`, options and key normalizer. Custom adapters can expose safe backend metadata through `Info`. See [critical-section locks](lockers.md) for scope and expiry.

## Bind the existing authorities

`LeaseAuthority` identifies a keyed singleton `IExclusiveLeaseStore`, a stable scope and an ordinal resource-name prefix. IDs must be unique within the host. Bind only low-cardinality coordination roles and avoid overlapping queries against the same store. The display kind (`Sql`, `Redis`, `InMemory`, `Custom`) describes the configured implementation; it neither selects a provider nor grants administrative capabilities.

```csharp
using Monica.Locker.Leases.Diagnostics;
using Monica.Modules;

// The host has already registered "background" as a keyed singleton
// IExclusiveLeaseStore, selected it for scheduler history cleanup, and configured its storage.
builder.AddMonica(monica =>
{
    monica.AddLeaseDiagnostics(options => options.Authorities.Add(new LeaseAuthority(
        id: "orders-maintenance",
        displayName: "Orders background coordination",
        storeKey: "background",
        scope: "orders-database",
        namePrefix: "outbox:",
        kind: LeaseAuthorityKind.Redis,
        allowRevocation: false)));
    monica.AddAuthorization(a => a.For(LockerPermissions.View).RequirePolicy("Operations"));
    monica.AddLockerUI(options =>
    {
        options.AutoRefreshSeconds = 30;
    });
});
```

Register the static `Operations` policy on the host. The workbench and scoped `LeaseDiagnosticsFacade` require `Locker.View` for inventory and exact reads, including cache hits. Grant `Locker.Revoke` separately to administrators who can revoke leases. The same checks apply to headless diagnostics. The inventory reader and cache are host-owned singletons. No HTTP endpoints are added automatically.

An existing scheduler authority can be exposed with a keyed alias to `IJobSchedulerStore.CoordinatorLeases`. Register that alias explicitly and use the scheduler's actual scope and resource prefix. Do not create an independent memory store merely to populate the UI. A wrapper implementing only `IExclusiveLeaseStore` remains read-only even when its underlying database provider supports administration.

## Refresh and source evidence

| Option | Default | Behavior |
| --- | --- | --- |
| `ModuleLockerUIOption.AutoRefreshSeconds` | 30 | Initial circuit preference: 0 (Off), 15, 30 or 60; unsupported values use 30 |
| `ModuleLeaseDiagnosticsOption.InventoryCacheDuration` | 15 seconds | Positive minimum interval between inventory attempts, including failures and manual refreshes |
| `ModuleLeaseDiagnosticsOption.QueryTimeout` | 10 seconds | Positive provider cancellation deadline for a read; a provider must still finish its actual task before admission is released |
| `ModuleLeaseDiagnosticsOption.MaxRecordsPerAuthority` | 500 | Presentation/cache limit, 1–10000; not a limit on the provider's enumeration |

Viewers in one process share one inventory read per authority. Each additional UI host can query the backend independently. Redis still performs a database-wide `SCAN`. Avoid high-cardinality prefixes. For a permitted resource outside the retained inventory, use exact lookup. It bypasses both enumeration and the cache.

Use `leaseRefresh` to override the initial interval. Automatic refresh pauses in hidden documents. Check each authority's `ObservedAtUtc` before comparing grants. Evaluate expiry against that source observation, never the viewer's clock. A failed refresh retains stale records and their original timestamp. An initial failure means evidence is unavailable. Expired SQL or memory rows can persist while expired Redis keys disappear. A missing record cannot establish ownership history.

## Operator revocation

Revocation requires `Locker.Revoke`, an authority with `allowRevocation: true` and a store implementing `ILeaseAdministration`. Confirm the resource and acknowledge possible overlap. Authorization is checked again at execution. Revocation targets the grant **currently held** on that resource, which may have changed since review. A missing record is a successful no-op.

Old work can continue until renewal or deadline. Revocation cannot interrupt it, fence external writes or guarantee immediate failover. Preserve transactional guards, idempotency and normal worker release. The action and outcome log the authority and resource. The host supplies operator identity and audit integration.
