# State stores

`monica.AddStateStore()` registers process-local `IMemoryStateStore` as the default unkeyed `IStateStore`. Inject `IStateStore` for `GetStateAsync<T>`, `SaveStateAsync`, `DeleteStateAsync`, `ExistAsync`, and ETag-guarded updates.

## Register default, distributed, and keyed stores

Select a shared distributed default on `AddStateStore()`:

```csharp
builder.AddMonica(monica =>
{
    monica.AddStateStore()
        .UseRedisStateStoreProvider(options =>
        {
            options.UseNormalConnection("redis", 6379);
            options.KeyPrefix = "my-app";
        });
});
```

- `SetCommonDistributedStateStoreProvider<TProvider>()` plugs in a custom `IDistributedStateStore`. Requesting distributed storage without registering a provider fails composition rather than falling back to memory.
- **Keyed stores:** use `AddKeyedCommonStateStore(key, useDistributed: true)`, `AddKeyedStateStore<TProvider>(key)`, or `AddKeyedRedisStateStore(key, configureOptions)`, and resolve via `GetRequiredKeyedService<IStateStore>(key)`. Keyed stores never replace the unkeyed default.
- **Shared Redis connections:** other Redis infrastructure can reuse `IRedisConnectionFactory.CreateConnection(RedisConnectionConfiguration, ERedisConnectionType)` directly (register multiplexers as host-owned singletons; Cluster mode requires database `0`; Sentinel control credentials are separate via `SentinelUser`/`SentinelPassword` unless using the single-password `UseSentinelConnection` helper).

## Provider semantics and TTL traps

| Behavior | Memory provider | Redis provider |
| --- | --- | --- |
| `TimeSpan.Zero` TTL | **Expires immediately** (omit or pass `null` for permanent) | **Makes entry permanent** (`DefaultTTL` is `null`; negative durations rejected) |
| Key prefixing | In-process only | Stores `<KeyPrefix>:<key>` (no AppId added); hash uses `data` and `version` fields |
| `ExistAsync` on `null` value | Returns `false` for null payload | Returns `true` when `data` field exists (including JSON `null`) |
| Concurrency & queries | In-memory ETag; `QueryStateAsync` varies | Conditional write/delete requires exact matching ETag (empty/`"0"` are not wildcards); use `TrySaveStateIfNotExistsAsync` for atomic create; `QueryStateAsync` unsupported; scans are non-atomic across primary nodes |

- Typed distributed values use the host's canonical JSON contract (emitting `required` nullable members explicitly as `null`). All participants sharing state must share connection, DB, prefix, and JSON contract.
- `ICancellationManager.ResetTokenAsync(key)` resets a cancelled key for reuse; previously returned tokens stay cancelled—call `GetOrCreateTokenAsync(key)` for the replacement.

## State store browser UI

`monica.AddStateStoreUI()` exposes `/state-store-dashboard` (data browser) and `/state-store-dashboard/providers` (registration inventory) under the host's shell access policy (`$monica-infra-ui`, `references/shell-and-access.md`).

- `MaxKeysPerPage` defaults to `50` (truncated scan snapshot with no cursor); TTL/ETag are point-in-time observations.
- Create, edit, and delete UI actions are enabled by default with independent option gates (bulk delete acts only on explicitly selected keys without per-key ETags; zero-second TTL input saves as permanent `null`).
