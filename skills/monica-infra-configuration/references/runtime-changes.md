# Runtime changes, history, and reload

For one known Managed type use [typed options editing](typed-editing.md). Use the scoped `ConfigurationFacade` for a schema-driven editor, multi-definition changes, preview, audit, rollback and reload. The Store persists raw documents. Effective state reflects provider precedence.

Supply the change reason on the request. The server captures the current caller for each commit, including imports submitted as a group. History, groups, stored documents and automatic snapshots share that identity. A manual capture or restore records the caller performing that operation. An allowed anonymous operation retains a null ID. Never accept an operator ID or display name from a form.

## Read the write target and submit a change

`GetDefinitionStateAsync(definitionKey)` returns the current definition, effective values, and its single write target. Inspect `WriteTargetKind`, `TargetSourceKey`, `TargetJson`, and the expected version or file revision. `TargetJson` is the schema-projected raw target JSON; a null string means no target document. A JSON null remains the JSON text `"null"`. Startup definitions are read-only.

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
            ExpectedVersion = state.WriteTargetKind == ConfigurationMutationTargetKind.MonicaEffectiveStore
                ? state.EffectiveValueVersion ?? 0 : null,
            ExpectedRevision = state.TargetRevision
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

| Target | Concurrency token |
| --- | --- |
| Monica Store | `ExpectedVersion`: 0 requires an absent document, a positive value requires that version, null skips the version check. |
| Managed JSON file | `ExpectedRevision`: observed file-content SHA-256 revision, or null to skip the check. |

All changes to a Store definition share its document version; all changes within one JSON file share its file revision. For same-Store groups, EF commits documents, history, and group in one transaction. File persistence uses a cross-process lock and same-directory atomic replacement. Changes across distinct physical targets commit independently. Inspect `TargetOutcomes` and individual `Outcomes` for the actual boundary.

- `BadRequest` returns structured `Issues` and readable `Message` for invalid candidate writes.
- `Conflict` means the expected version or revision no longer matches. Reload the relevant target and review the edits against its new original state.
- `Applied` or `PartiallyApplied` reports durable writes. `PostCommitIssues` may describe failed runtime reload, notification, audit, or capture. Avoid retrying already committed commands.

`Remove`, `Set(null)`, and `Set([])` have distinct meanings. Patch only the paths the operator edits. Keep raw target omission and inheritance intact when changing a root, object, or list. See [options and validation](options-and-validation.md).

## Definition publication and manual managed values

`GetDefinitionPublicationOverviewAsync` provides revision audit, current publisher observations, and schema changes. `GetDefinitionPublishersAsync()` returns the mapping of all Managed definition keys to publisher states in a single bulk operation. `GetDefinitionChangeImpactAsync` reports the logical services associated with the selected paths.

Definition revision, schema version, and schema hash describe publication history. Value commits and historical rollbacks use the current definition and the target concurrency token.

In Manual mode, startup does not publish definition metadata, automatically seed missing target documents, or subscribe to EventBus reload notifications. Explicit edits use the same preview and apply APIs with ordinary target versions. `PurgeDefinitionAsync` and `IConfigurationSnapshots.DeleteAsync` are unavailable; `MaintenanceReadOnlyReason` identifies the restriction.

## Undo audited changes

Query audit histories with `GetHistoryAsync` or `QueryHistoryPageAsync`. Use `PreviewHistoryRollbackAsync(historyIds)` to inspect the current raw values and issues. Restore selected paths with `RollbackHistoriesAsync(historyIds, reason)`, or an entire group with `RollbackGroupAsync(groupId, reason)`. Rollback restores historical old values with stable-key list addressing or whole-list restoration for unkeyed lists, validates against the current definition, and appends audit history.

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

A Store-only capture reads and saves documents atomically. For a single Store commit, the automatic snapshot shares the transaction with values and history. When managed JSON files participate, capture follows persistence. Check `PostCommitIssues` for `SnapshotCapture` failures.

Inject `IConfigurationSnapshots` within a scope. `CaptureAsync(reason, ct)` records the caller and returns a summary with `SnapshotId`. Automatic captures inherit the group's caller and reason. Use `ListAsync(beforeId: id)` for earlier snapshots, `GetAsync` for details and `CompareAsync` for saved differences.

```csharp
var preview = await snapshots.PreviewRestoreAsync(snapshotId, ct);
if (preview.IsSuccess() && preview.Data is { CanApply: true, Targets.Count: > 0 })
{
    var result = await snapshots.RestoreAsync(new ConfigurationSnapshotRestoreRequest
    {
        SnapshotId = snapshotId,
        Reason = "Restore the approved settings"
    }, ct);
    // Inspect result.Data?.ApplyResult and SkippedDefinitionKeys.
}
```

Restore revalidates current definitions and concurrency tokens, records changes in history and can trigger another snapshot. It removes targets captured as absent, leaves uncaptured definitions alone and reports retired or unavailable definitions in `SkippedDefinitionKeys`.

## Reload and distributed invalidation

The EventBus reload signal handler uses `ExecutionTransactionMode.Inherit`. Receiving a signal does not start an application database transaction. Check the target host's effective value separately from the original Store commit.

After durable persistence the coordinator attempts local reload and notification. Use `GetRuntimeReloadStatusAsync()` for Store projection diagnostics and `ReloadRuntimeConfigurationAsync()` to refresh this host. `BroadcastReloadAllAsync()` requests best-effort refresh on other instances.

Call `.UseEventBus()` on `AddConfiguration(plan)` with a cross-host provider supporting per-instance subscriptions, such as native Kafka. For a keyed provider, use `.UseEventBus(key, bridge => bridge.TopicName = topic)`. The key selects the same `IEventBus` for publishing and subscribing. In-process delivery cannot reach other instances. Each online Automatic instance subscribes independently to invalidation metadata on `monica.configuration.reload` by default and reads values from its configured target. Use a stable logical-service `PublisherKey` shared across that service's instances. It defaults to application name. Manual hosts refresh on demand.

These notifications are best effort. A change during startup, disconnection or an outage can be missed. Refresh from the configured target to reconcile a stale instance. There is no periodic catch-up.

See [configuration workbench](configuration-workbench.md) for operator tools.
