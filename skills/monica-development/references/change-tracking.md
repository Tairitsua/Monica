# Typed change tracking and replay

`Monica.ApplicationModel.ChangeTracking` models accepted changes independently of EF and delivery (persistence helpers live in `Monica.Repository.ChangeTracking`, and the source generator lives in `Monica.Generators` under `Monica.Generators.ChangeDataGenerator`). Use `ChangeEntry<TEntity, TData, TSource>` with `IChangeData<TEntity>` and `ChangeChain<TEntity, TEntry, TData, TSource>`. Generated data defaults to `<Entity>ChangeDataGen` in the entity's namespace. The application owns its `DataJson` field names.

An entry's complete `ChangeOrderKey` is `(SortTimeTicks ?? OrderTime.Ticks, HistoricalOrder ?? long.MaxValue, Id)`, with `Guid.CompareTo` identity comparison (canonical UUID field order). `Id`, rollback targets, and `RollbackBy` use `Guid`; source and operation references remain application-owned strings. `OrderTime` uses `ActualEffectTime ?? AlterTime` plus `OffsetAdjust` in microseconds. New equal-time entries sort by stable ID; adding an entry never changes its timestamp or offset. `ShouldReconstruct` compares the complete key, including equal timestamps. Applications assign a UUIDv7 directly at creation, before any repeatable side effect, and preserve it across retry, import, and synchronization.

`ChainJsonParseBridge` reads schema version 3. When importing a chain, assign stable entry IDs and use them for every reference, including rollback targets. The raw `(tracingData, entries)` constructor expects the intended equal-time ordering in `HistoricalOrder`. Verify replay order, the reconstructed projection, and rollback flags before using imported data.

Rollback entries contain a nonempty set of target IDs. Targets must already exist when a chain is accepted; missing targets, cycles, and duplicate entry IDs fail. Dependencies, rather than timestamp order, determine whether rollback instructions themselves are active. Multiple active rollback instructions keep a target inactive until all are undone. `RollbackBy` is a derived diagnostic value and is recomputed on load; it is not authoritative persistence. An empty target collection behaves as ordinary change data.

Replay starts from the fixed baseline and applies active normal entries in business order. It does not publish events, query databases, refresh routes, or perform audit writes. `DataJson` replacement invalidates cached typed data; mutations of `Data` require `RefreshDataJson()` before persistence. Treat accepted entry data and order keys as immutable after insertion.

`CreateRollbackAlterItemBySourceId` accepts an optional operation time; it selects known direct and related source targets whose original alteration time precedes that boundary. A retry owner should carry the original operation time across attempts. Omitting it uses the current local time.

## Generate tracked state

Implement `Monica.Repository.ChangeTracking.Abstractions.IChangeTrackedEntity` to generate change data. `[GenerateChangeData]` can override `Namespace`, `ClassName` or both. The source hint is `<Namespace>.<ClassName>.g.cs`. Entities may share a simple name across namespaces. Keep the fully qualified generated type names distinct.

The generator includes public settable properties except ignored metadata, `Id`, `ExtraProperties` and `ConcurrencyStamp`. `[ChangeEntryProperty(Title = "Dock")]` sets `PropertyChange.DisplayName`. Titles preserve quotes and line breaks. Use `Ignore = true` to exclude identity, audit and independent projections.

Owned and optional navigation paths stop before revisiting a type, including the root. For example, `Shipment.Details.Shipment` stops at the back reference while `Shipment.Details.Schedule.Hours` contributes `Hours`. Keep flattened leaf names unique across paths. With no tracked leaves, `GetChanges()` returns an empty sequence.

Generated `CopyTrackedState(source, target)` copies the generated field set, including nulls and empty collections, while retaining existing optional navigation objects. If the source navigation is missing, tracked fields reset to a new navigation's defaults. Required owned objects must already exist. Applications normalize child keys and tracked collection identities and preserve custom state outside generated data. Do not map a replayed whole entity onto a live tracked aggregate.

## Persist and verify changes

The application owns a transaction covering projection, accepted facts, concurrency checks, and Outbox intents. A later entry can use an incremental apply when its full key exceeds the accepted tail and it is not a rollback; otherwise rebuild from baseline and accepted facts. Persist source references and frozen rollback targets with the entry, without deriving them again during replay. The framework does not impose table counts, database locks, retries, or event sourcing on every consumer.

Behavioral checks: `tests/Test.Monica.Persistence/ChangeTracking/ChangeChainOrderingTests.cs` covers equal-time permutations, legacy positions, rollback dependencies, malformed chains, and data-cache invalidation.
