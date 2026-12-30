# Runtime changes, history, and reload

For one known Managed type use [typed options editing](typed-editing.md). Use the scoped `ConfigurationFacade` for local definitions, reads and edits, `ConfigurationHistoryFacade` for audit and rollback, and `ConfigurationDiagnosticsFacade` for source, storage and reload operations.

Supply the change reason on the request. The server captures the current caller for each commit, including imports submitted as a group. History, groups, stored documents and automatic snapshots share that identity. A manual capture or restore records the caller performing that operation. An allowed anonymous operation retains a null ID. Never accept an operator ID or display name from a form.

## Read the write target and submit a change

`GetDefinitionStateAsync(definitionKey)` returns a local definition and its effective values. For Managed settings, `TargetJson` contains the raw Store document projected onto known fields, before deployment overrides. A missing document has null text, distinct from the JSON literal `null`. Startup definitions are read-only.

For example, stage a Store-backed setting using its observed `EffectiveValueVersion`:

```csharp
using Monica.Configuration.Models;
using Monica.Core.Results;

var stateResult = await facade.GetDefinitionStateAsync("orders");
if (stateResult.IsFailure() || stateResult.Data is not { } state)
    return;

var request = new ConfigurationMutationGroupApplyRequest
{
    Label = "Update order batch settings",
    Commands =
    [
        new ConfigurationMutationCommand
        {
            RequestId = Guid.CreateVersion7().ToString("D"),
            DefinitionKey = state.Definition.DefinitionKey,
            LogicalPath = LogicalPath.FromProperties("minimum"),
            MutationKind = ConfigurationMutationKind.Set,
            Value = ConfigurationStoredValue.FromJson("15"),
            ExpectedVersion = state.EffectiveValueVersion ?? 0
        }
    ]
};

var review = await facade.PreviewMutationGroupAsync(request);
if (review.IsFailure() || review.Data?.CanApply != true)
    return;

var saved = await facade.ApplyMutationGroupAsync(request);
```

`PreviewMutationGroupAsync` returns `Ok` with `CanApply` and structured `Issues` on a completed dry run, including a candidate with rule violations. Apply checks the current candidate once before committing. `MutateAsync` provides the same behavior for a single path. Review the actual apply outcome.

## Optimistic concurrency and durable outcomes

Each submitted definition uses one observed `ExpectedVersion`. Zero requires a missing row. Use the observed positive version even when a document was removed. Omission permits a programmatic write based on the state read during preparation. Retain the observed version throughout an interactive edit.

- `Rejected` reports validation failures without writing.
- `Conflict` requires another read and review.
- `Applied` commits all changes, history and any automatic snapshot in one transaction. Inspect `PostCommitIssues` for failed local reloads and notifications. Do not retry a successful commit to repair a notification.

`Remove`, `Set(null)` and `Set([])` have distinct meanings. Patch only reviewed paths. Current CLR definitions drive validation. Unregistered documents stay in the Store and cannot be edited from this host. Use `GetUnregisteredDocumentsAsync` on diagnostics to list their keys and versions. Only purge a key after all hosts have stopped using it. A purged key must never be reused.

## Review write impact

`ConfigurationChangeImpact` in `Monica.Configuration.Models` is ordered by severity. Use the maximum for a batch, service or other group of known paths.

| Impact | What the declarations cover |
| --- | --- |
| `OnlineReloadable` | Every affected node declares support for online reload. |
| `NeedsReview` | At least one node has unknown behavior and none requires restart. Check the consumers before relying on the new value. |
| `RestartRequired` | At least one affected node requires a process restart. |

The scanner resolves inheritance once. A write includes the addressed node and all its descendants, including list items and dictionary values described by templates. A leaf edit excludes siblings. Replacing or removing a parent includes unchanged descendants. A snapshot restore writes the root of every changed document. Historical rollback uses the current schema for its submitted paths.

`definition.ResolveImpact(path)` works without reading the Store. A path outside the schema returns `null`. Handle such paths before aggregating. For an empty set, a nullable maximum is `null`.

```csharp
var impacts = commands.Select(command =>
    registry.GetRequired(command.DefinitionKey).ResolveImpact(command.LogicalPath)
    ?? throw new InvalidOperationException("Path outside the active schema."));
ConfigurationChangeImpact? impact = impacts.Select(value => (ConfigurationChangeImpact?)value).Max();
```

Read `Impact` from a valid group, history or snapshot preview and check it again on the applied group (`ApplyResult` for snapshots). Each committed command carries its own `Result.Impact`. Invalid or empty previews and groups with no committed commands have no impact. Reload and notification still run after a commit at every severity. A failed refresh is a separate `PostCommitIssues` entry and cannot change the declaration.

## Undo audited changes

Query the history facade with `GetHistoryAsync` or `QueryHistoryPageAsync`. Pass the reviewed history IDs to `PreviewHistoryRollbackAsync(ids, ct)`, then use `RollbackHistoriesAsync(ids, preview.ExpectedVersions, reason, ct)`. For a whole group, preview all group rows and use `RollbackGroupAsync(groupId, preview.ExpectedVersions, reason, ct)`. Rollback appends a new group. The original audit remains unchanged.

## Capture and restore snapshots

A snapshot records all selected raw targets, including absent documents. It excludes runtime overrides and CLR defaults. Saving or deleting a snapshot leaves values and audit history intact.

Snapshots are opt-in. `UseSnapshots()` enables manual capture for all Managed definitions. Custom stores need `IConfigurationSnapshotStore` only when enabled. Both built-in stores support snapshots.

```csharp
builder.AddMonica(monica =>
{
    monica.AddConfiguration(plan).UseSnapshots(options =>
    {
        options.IncludeCategories("Routing", "Limits");
        options.CaptureOnChange = true;
        options.ProtectLatest = true;
    });
});
```

Set `Include` for custom selection. Scope changes affect future captures. Both switches default to false. Only changes within the scope trigger automatic capture.

Both built-in Stores capture full snapshots. An automatic capture failure aborts the entire commit.

Inject `IConfigurationSnapshots` within a scope. `CaptureAsync(reason, ct)` records the caller and returns a summary with `SnapshotId`. Automatic captures inherit the group's caller and reason. Use `ListAsync(beforeId: id)` for earlier snapshots, `GetAsync` for details and `CompareAsync` for saved differences.

```csharp
var preview = await snapshots.PreviewRestoreAsync(snapshotId, ct);
if (preview.IsSuccess() && preview.Data is { CanApply: true, Targets.Count: > 0 })
{
    var result = await snapshots.RestoreAsync(new ConfigurationSnapshotRestoreRequest
    {
        ExpectedVersions = preview.Data.ExpectedVersions,
        SnapshotId = snapshotId,
        Reason = "Restore the approved settings"
    }, ct);
    // Inspect result.Data?.ApplyResult and SkippedDefinitionKeys.
}
```

Restore revalidates current definitions and concurrency tokens, records changes in history and can trigger another snapshot. It removes targets captured as absent, leaves uncaptured definitions alone and reports definitions unavailable on this host in `SkippedDefinitionKeys`.

## Reload and distributed invalidation

The EventBus reload signal handler uses `ExecutionTransactionMode.Inherit`. Receiving a signal does not start an application database transaction. Check the target host's effective value separately from the original Store commit.

After commit the coordinator reads changed documents together. Managed Options monitors are notified only when their effective section changes. Use the diagnostics facade for refresh operations. Use `GetRuntimeReloadStatusAsync()` for Store projection diagnostics and `ReloadRuntimeConfigurationAsync()` to refresh this host. `BroadcastReloadAllAsync()` requests best-effort refresh on other instances.

Call `.UseEventBus()` on `AddConfiguration(plan)` with a cross-host provider supporting per-instance subscriptions, such as native Kafka. For a keyed provider, use `.UseEventBus(key, bridge => bridge.TopicName = topic)`. The key selects the same `IEventBus` for publishing and subscribing. In-process delivery cannot reach other instances. Each online Automatic instance subscribes independently to invalidation metadata on `monica.configuration.reload` by default and reads values from its configured target. Use a separate topic or provider namespace for each independent Store. Manual hosts refresh on demand.

These notifications are best effort. A change during startup, disconnection or an outage can be missed. Refresh from the configured target to reconcile a stale instance. There is no periodic catch-up.

See [configuration workbench](configuration-workbench.md) for operator tools.
