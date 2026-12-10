# Inspect and change managed values

Register `AddConfiguration(plan)` from [bootstrap and stores](bootstrap-and-stores.md) and inject `ConfigurationFacade` for inspection, preview, mutation, history, rollback, and reload. Always inspect the returned `Result<T>`: a failed apply preserves structured rejection details in `Data.ValidationPreview`, and a committed apply can report `PostCommitIssues`.

Framework-created mutation, group, history, and reload-signal IDs use UUIDv7 (`D` format); reuse an accepted operation ID on retries rather than treating UUID order as a business revision.

## Inspect definitions and winning sources

- Call `GetDefinitionsAsync()` to list definition keys and `GetDefinitionStateAsync(definitionKey)` for schema, version, and original values.
- Call `GetSourceChainAsync(definitionKey, LogicalPath.FromProperties("minimum"))` to inspect contributing providers in priority order (use configuration aliases, not CLR property names).
- Call `GetConfigurationSourcesAsync()` or `GetConfigurationSourceInventoriesAsync()` for the runtime provider stack.
- **Shape-aware precedence trap:** an explicit `null` or empty object/list in a higher provider blocks lower descendants (`IsEffective = false`). Constructor defaults can supply an effective member with no winning provider hit, so never assume the first source-chain entry is the winner.
- Effective-state, source, history, and unified-version reads return original values to authorized workbench callers. Sensitivity follows the selected path and its ancestors. Runtime validation, Startup diagnostics, and health reports mask sensitive values, rule messages, and stable keys.
- For editing, call `GetEditableScopeSnapshotAsync`. Use the captured schema hash, document version, and file revision with the resulting mutations. Check `GetWriteSources` for the actual write path. A whole-container write requires a single writable owner, or the managed store for a default-only value. Reopen after a source reload or a concurrency conflict.

## Preview and apply mutation groups

`ValidateCandidateValue(definition, scopePath, json)` always returns `Fragment` / `SchemaOnly` coverage and cannot authorize saving an aggregate. Use `PreviewMutationGroupAsync` followed by `ApplyMutationGroupAsync` for whole-object and paired-field edits:

```csharp
using Monica.Configuration.Models;
using Monica.Core.Results;

var stateResult = await facade.GetDefinitionStateAsync("orders");
if (!stateResult.IsSuccess() || stateResult.Data is not { } state)
    throw new InvalidOperationException(stateResult.Message);

var request = new ConfigurationMutationGroupApplyRequest
{
    Label = "Change order batch range",
    Commands = [Set("minimum", "30"), Set("maximum", "40")]
};
var previewResult = await facade.PreviewMutationGroupAsync(request, cancellationToken);
if (!previewResult.IsSuccess() || previewResult.Data is not { } preview || !preview.CanApply)
    return; // Inspect preview.Definitions and Problems; retain draft.

var applyResult = await facade.ApplyMutationGroupAsync(request with
{
    ExpectedValidationFingerprint = preview.ValidationFingerprint
});
if (!applyResult.IsSuccess() || applyResult.Data is not { } applied)
    return; // Inspect applyResult.Data?.ValidationPreview on rejection.

ConfigurationMutationCommand Set(string alias, string json) => new()
{
    RequestId = Guid.NewGuid().ToString("N"),
    DefinitionKey = state.Definition.DefinitionKey,
    LogicalPath = LogicalPath.FromProperties(alias),
    MutationKind = ConfigurationMutationKind.Set,
    Value = ConfigurationStoredValue.FromJson(json),
    ExpectedSchemaVersion = state.Definition.SchemaVersion,
    ExpectedSchemaHash = state.Definition.SchemaHash,
    Target = new ConfigurationEffectiveStoreMutationTarget
    {
        ExpectedVersion = state.EffectiveValueVersion ?? 0
    }
};
```

Key apply and preflight contracts:
- **Reuse the exact commands and `RequestId`s** from preview to apply. `ExpectedValidationFingerprint` is an opaque, process-scoped token (refresh after host restart or replica change). Apply always re-validates.
- **Multiple target reports:** `Preview.Definitions` validates both `Target = StoredDocument` (the complete store document) and `Target = EffectiveAggregate` (the resulting production view including higher providers). Both must pass; `HasEffectiveChange = false` flags a shadowed edit without waiving stored-document validation.
- **Atomicity and boundaries:** paired commands targeting one effective-store definition commit once with one version increment (e.g., changing `10..20` to `30..40` never saves an invalid `30..20` intermediate). Distinct definitions or physical JSON files (`ConfigurationExternalSourceMutationTarget`) commit independently without a distributed transaction; preflight checks every nonempty adoption subset and rejects groups spanning more than 8 independent provider boundaries per aggregate as `UnprovableAdoption`.
- **`RuntimeOutOfSync` drift block:** preflight compares physical files and stored effective versions against the loaded projection. On `RuntimeOutOfSync`, call `ReloadRuntimeConfigurationAsync()` and obtain a fresh preview.
- `MutateAsync` / `MutateSourceAsync` remain single-command shortcuts in Automatic mode only.

## Manual managed values

In Manual hosts (`Application:AutonomousWork = false`), inspect `ConfigurationDefinitionSummary.CanMutate` and `MutationReadOnlyReason` before attempting writes:
- Edits require an active published definition, an existing effective document, and matching key, section, schema version/hash, and validation contract/revision. Manual mode never creates missing documents or migrates older stored shapes.
- Only `ConfigurationEffectiveStoreMutationTarget` is writable; JSON deployment/external files are read-only.
- Callers **must** use `PreviewMutationGroupAsync` + `ApplyMutationGroupAsync` with `ExpectedValidationFingerprint` (`MutateAsync` is unavailable in Manual mode).
- Purging definitions and deleting saved versions are unavailable in Manual mode.

## Roll back under the current contract

- **Field/group history rollback:** query with `GetHistoryAsync(definitionKey, path)` or `QueryHistoryPageAsync`, preview with `PreviewHistoryRollbackAsync([historyId])`, and apply with `RollbackHistoryAsync(historyId, planToken)`.
- **Unified version rollback:** disabled by default; opt in via `UseUnifiedVersionControl()` with explicit inclusion filters. Call `PreviewUnifiedVersionRollbackAsync(version)`, then `RollbackUnifiedVersionAsync(new ConfigurationUnifiedVersionRollbackRequest { Version = version, PreviewFingerprint = preview.PreviewFingerprint })`.
- Rollback always validates historical values against the **current** object code and contributing siblings, writes new values, and appends new history rather than deleting prior rows.

## Reload and distributed invalidation

After a commit, the coordinator attempts targeted local reload (or full reload for writable JSON files); inspect `PostCommitIssues` if reload fails. Use `GetRuntimeReloadStatusAsync()` to detect drift, `ReloadRuntimeConfigurationAsync()` to recover locally, and `BroadcastReloadAllAsync()` for best-effort remote refresh.

For cross-replica invalidation, chain `.UseEventBus()` on `AddConfiguration(...)` with a default or keyed `IDistributedEventBus` that supports per-instance subscriptions, such as native Kafka.

- Each online Automatic host gets its own subscription to the reload topic. The bridge publishes only invalidation metadata on `monica.configuration.reload` by default, and receivers refresh their local projection from the store.
- Startup loads the current stored values. Distributed notifications are best effort, so use the reload status check to detect missed updates and reload the affected instance.
- Set a stable `ModuleConfigurationOption.PublisherKey` per logical service shared across replicas (defaults to application name).
- The bridge handler uses `ExecutionTransactionMode.None` to run outside an application UnitOfWork. Manual hosts reload on demand.
- For operator UI setup and workspace diagnostics, see [configuration workbench](configuration-workbench.md).
