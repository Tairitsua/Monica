# Runtime changes, history, and reload

For one known Managed type use [typed options editing](typed-editing.md). Use the scoped `ConfigurationFacade` for a schema-driven editor, multi-definition changes, preview, audit, rollback and reload. The Store persists raw documents. Effective state reflects provider precedence.

Supply the change reason on the request. The server captures the current caller for each commit, including imports submitted as a group. History, groups, stored documents and unified versions use that identity. Restoring a history entry, group or version records the person performing the rollback. An allowed anonymous operation retains a null ID. Never accept an operator ID or display name from a form.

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

In Manual mode, startup does not publish definition metadata, automatically seed missing target documents, or subscribe to EventBus reload notifications. Explicit edits use the same preview and apply APIs with ordinary target versions. `PurgeDefinitionAsync` and `DeleteUnifiedVersionAsync` are unavailable; `MaintenanceReadOnlyReason` identifies the restriction.

## Roll back history and unified versions

Query audit histories with `GetHistoryAsync` or `QueryHistoryPageAsync`. Use `PreviewHistoryRollbackAsync(historyIds)` to inspect the current raw values and issues. Restore selected paths with `RollbackHistoriesAsync(historyIds, reason)`, or an entire group with `RollbackGroupAsync(groupId, reason)`. Rollback restores historical old values with stable-key list addressing or whole-list restoration for unkeyed lists, validates against the current definition, and appends audit history.

Unified version capture is disabled by default. Enable it with `UseUnifiedVersionControl()` and at least one inclusion filter (`IncludeUnifiedVersionDefinitions`, `IncludeUnifiedVersionCategories`, or `UseUnifiedVersionFilter`). Captures save each target's raw document, including missing documents, source key, and display metadata.

```csharp
var preview = await facade.PreviewUnifiedVersionRollbackAsync(version);
if (preview.IsSuccess() && preview.Data?.CanApply == true)
{
    var rollback = await facade.RollbackUnifiedVersionAsync(new ConfigurationUnifiedVersionRollbackRequest
    {
        Version = version,
        Reason = "Restore the prior approved settings"
    });
    // Inspect rollback.Data?.ApplyResult and SkippedDefinitionKeys.
}
```

Both preview and execution resolve the current targets once and list skipped retired or unavailable definitions in `SkippedDefinitionKeys`. Restoring a capture removes a document that was absent and restores stored values even when an environment override masks them.

## Reload and distributed invalidation

After durable persistence the coordinator attempts local reload and notification. Use `GetRuntimeReloadStatusAsync()` for Store projection diagnostics and `ReloadRuntimeConfigurationAsync()` to refresh this host. `BroadcastReloadAllAsync()` requests best-effort refresh on other instances.

Call `.UseEventBus()` on `AddConfiguration(plan)` with a distributed provider supporting per-instance subscriptions, such as native Kafka. For a keyed provider, use `.UseEventBus(key, bridge => bridge.TopicName = topic)`. Both forms return the Configuration registration. Each Automatic instance receives invalidation metadata on `monica.configuration.reload` by default and reads values from its configured target. Use a stable logical-service `PublisherKey` shared across that service's instances. It defaults to application name. Manual hosts refresh on demand.

See [configuration workbench](configuration-workbench.md) for operator tools.
