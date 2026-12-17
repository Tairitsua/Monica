# State stores

`monica.AddStateStore()` registers process-local `IMemoryStateStore` as the default unkeyed `IStateStore`. Inject `IStateStore` for `GetStateAsync<T>`, `SaveStateAsync`, `DeleteStateAsync`, `ExistAsync`, and ETag-guarded updates.

## Register default, distributed, and keyed stores

Select a shared distributed default on `AddStateStore()` (install `Monica.StateStore.Redis` for `UseRedisStateStoreProvider`):

```csharp
builder.AddMonica(monica =>
{
    monica.AddStateStore()
        .UseRedisStateStoreProvider(options =>
        {
            options.UseNormalConnection("redis", 6379);
            options.KeyPrefix = "my-app";
        })
        .AddKeyedRedisStateStore("exports", options =>
        {
            options.UseNormalConnection("redis", 6379);
            options.KeyPrefix = "my-app:exports";
        });
});
```

- `SetCommonDistributedStateStoreProvider<TProvider>()` plugs in a custom `IDistributedStateStore`. Requesting distributed storage without registering a provider fails composition rather than falling back to memory.
- Custom providers can derive from `StateStoreBase` or `DistributedStateStoreBase`. Both have parameterless constructors. Only providers that log need to inject `ILogger<TProvider>`.
- **Keyed stores:** both Redis calls return the StateStore registration. Each key has its own Redis profile and leaves the default unchanged. Alternatives include `AddKeyedCommonStateStore(key, useDistributed: true)` and `AddKeyedStateStore<TProvider>(key)`. Resolve via `GetRequiredKeyedService<IStateStore>(key)`.
- **Shared Redis connections:** other Redis infrastructure can reuse `IRedisConnectionFactory.CreateConnection(RedisConnectionConfiguration, ERedisConnectionType)` directly (register multiplexers as host-owned singletons; Cluster mode requires database `0`; Sentinel control credentials are separate via `SentinelUser`/`SentinelPassword` unless using the single-password `UseSentinelConnection` helper).

To diagnose a slow first connection, group factory logs by process and `ConnectionAttempt`. `StageElapsedMs` measures the driver call to open the Sentinel control connection (`Sentinel`) or discover and connect to the managed primary (`Sentinel-Primary`). `TotalElapsedMs` is cumulative from the start of that attempt. Compare these fields on success or failure. A warning that a connection will reconnect in the background means the driver returned before connectivity was established.

## Provider semantics and TTL traps

| Behavior | Memory provider | Redis provider |
| --- | --- | --- |
| `TimeSpan.Zero` TTL | **Expires immediately** (omit or pass `null` for permanent) | **Makes entry permanent** (`DefaultTTL` is `null`; negative durations rejected) |
| Key prefixing | In-process only | Stores `<KeyPrefix>:<key>` (no AppId added); hash uses `data` and `version` fields |
| `ExistAsync` on `null` value | Returns `false` for null payload | Returns `true` when `data` field exists (including JSON `null`) |
| Concurrency | In-memory ETag | Conditional writes and deletes require the exact ETag. Empty values and `"0"` are not wildcards. Use `TrySaveStateIfNotExistsAsync` for atomic creation. |

Use `GetStateAsync<T>` for a known key or a bulk read for a set of keys. For pattern discovery, check `EStateStoreCapabilities.KeyScanning` before calling `ScanKeysAsync`. Redis scans across primary nodes are non-atomic. Store searchable fields in a separate index when lookups depend on payload content.

- Typed distributed values use the host's canonical JSON contract (emitting `required` nullable members explicitly as `null`). All participants sharing state must share connection, DB, prefix, and JSON contract.
- `ICancellationManager.ResetTokenAsync(key)` resets a cancelled key for reuse; previously returned tokens stay cancelled—call `GetOrCreateTokenAsync(key)` for the replacement.

When a Redis operation wraps a storage failure in `InvalidOperationException`, inspect its `InnerException` for the original driver or serialization error. Redis cancellation still propagates separately. Correlate failures by the structured key, pattern or bulk count.

## Persist task progress

`monica.AddTaskProgress()` uses local memory. For shared storage, configure a distributed provider and select `monica.AddTaskProgress().UseDistributedStorage()`. Enable `UseDistributedTaskProgress` for resumption.

Use one writer per ID. `AutoUpdateDuration` defaults to `null` for immediate saves. Periodic saves require at least one millisecond. `CreateOrResumeTaskProgressAsync` awaits the current local automatic save before reading. Continue with the returned instance. Await `CompleteTaskAsync` or `CancelTaskAsync` before shutdown. Disposal only stops future ticks.

A failed cancellation reset during fresh creation is logged and creation continues. A failed periodic save is logged and the next tick can retry. Search by `TaskId`. Explicit save, finish and cancel failures propagate as `InvalidOperationException` with the original cause.

## State store browser UI

`monica.AddStateStoreUI()` exposes `/state-store-dashboard` (data browser) and `/state-store-dashboard/providers` (registration inventory) under the host's shell access policy. See `$monica-infra-ui` (`references/shell-and-access.md`). The inventory groups registrations by configured destination and database when target metadata is available. It shows prefix overlap, option-profile fallback, provider capabilities and the current caller’s write permissions. Authorized operators can inspect read-only option diagnostics with sensitive values masked. Registration evidence does not establish backend health.

The scoped `StateStoreFacade` requires `StateStore.View` for provider inventory, searches and values. This sensitive read also controls both browser pages. The provider option inspector reads through the scoped `ModuleDiagnosticsFacade` and requires `ModuleSystem.View`. Store operations use their own runtime registrations.

- Scan-capable providers run `DefaultScanPattern` (default `*`) when opened without a submitted query. Set `AutoScanOnOpen = false` for explicit-only scans. `MaxKeysPerPage` caps the displayed snapshot at 50 by default; the total counts all matches and there is no cursor. The `provider` query value carries the opaque registration identity. `q` and `mode` carry the submitted query and `key` addresses a selected result. Both routes use `inspect` and `tab` for provider evidence. Draft edits leave the last completed query visible until submission.
- Exact lookup distinguishes missing keys from keys stored in an incompatible Redis format. The built-in memory browser reads the value and ETag from the same entry. TTL is a separate observation. The browser writes as `object`. A memory entry written as a more specific type can reject this update even with the right ETag. Reload and use the owning application to modify such entries. The shared JSON viewer displays a formatted projection alongside field and exact raw views. See `$monica-ui-components` (`references/json.md`).
- Select all applies to the eligible keys visible at the time of the click. Clearing a local filter keeps that selection. A new result or provider discards it, including late clicks on identical key names. Clear and bulk delete require the same result and exact key set shown by the toolbar. If either changes before the click arrives, use the updated toolbar. Verify the provider and key list in the confirmation before deleting.
- Grant `StateStore.Write` for creation and editing and `StateStore.Delete` for single or bulk deletion. Both require the corresponding provider capability. Unconfigured permissions deny the action. Creation uses create-if-absent. The editor accepts strict JSON and plain text. A blank TTL uses the provider default. Invalid or out-of-range drafts block saving. The editor waits for the admitted write and any read-back to finish before closing. Zero keeps Redis keys permanent and immediately expires Memory keys. Redis bulk deletion acts on an explicit selection and checks each compatible key's ETag independently.
