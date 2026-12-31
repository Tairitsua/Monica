# Configuration operator workbench

`monica.AddConfigurationUI()` (package `Monica.Configuration.UI`) registers the Configuration workspaces on the Console surface and supplies their localization resources. Add `monica.AddUIShell()` only if the host needs the shared navigation layout. Complete a web host with `app.UseMonica()` and `app.MapMonica()`.

```csharp
builder.AddMonica(monica => monica.AddConfigurationUI());
```

Configure host rules for the scoped `ConfigurationFacade` and the Console pages. `Configuration.View` permits state, history, snapshot, source inventory, validation and storage inspection. The server withholds sensitive values, raw historical documents and source file paths, including nested source descriptors. Keep source keys and display names safe to share. Add `Configuration.ViewSensitive` for unmasked evidence, debug output, file paths and contents. The debug page is a separate Console component requiring `Configuration.ViewSensitive`. For an optional link to the ordinary state page, check `IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.ConfigurationState, ct)` on `IPageAccess`.

Grant `Configuration.Edit` for mutation previews, writes, manual snapshot capture and restores, `Configuration.Reload` for local and broadcast reloads, and `Configuration.Purge` for permanent definition or snapshot deletion. Grant the page read permission separately to operators using the workbench. The embedded comparison uses the permissions of the configuration page or operation that displays it. Programmatic configuration stores and binding remain independent of operator permissions.

The workbench has three entry points. State handles local definitions, History includes snapshots, and Diagnostics groups source, storage and protected debug views.

## Workspaces and routes

| Route | Purpose |
| --- | --- |
| `/configuration/state` | Inspect effective values and the configured target, stage path edits, and review or save drafts. |
| `/configuration/sources` | Open Diagnostics and inspect provider precedence, shadowed values and permitted source contents. |
| `/configuration/storage` | Inspect Store audit and capability evidence, runtime validation, reload status, and broadcast actions. |
| `/configuration/history` | Browse audited values, open groups with `?view=groups`, view differences and restore selected paths. |
| `/configuration/history?view=snapshots` | When enabled, save a snapshot, compare the newest 200 retained snapshots, preview a restore or delete a snapshot. |
| `/configuration/debug` | Inspect host configuration entries and their winning providers. |

Use `q` in a state, source, debug, or snapshot URL to share a search. Keep confidential terms out of URLs. In the state catalog, press `/` outside editable fields to focus search, use the arrow keys to highlight a result, and press Enter to inspect it. Enter waits for results matching the typed query. Clearing or replacing the query before results arrive cancels the pending selection. After a result opens, further searches keep the selected editor target. Escape clears the search.

State search matches definition and field metadata. The Values switch includes effective-value search and excludes sensitive fields and sensitive aggregates. Select a definition or logical path using the catalog, search result, or links from another workspace. Values, draft differences, history, and snapshots mask declared sensitive values; reveal explicitly when required.

## Editing and diagnostics

- Startup displays the frozen actual values beside the current deployment candidate and restart status.
- Managed rows show the effective value, winning provider and stored value. A draft retains the original document version. The header shows the [impact of writing the whole document](runtime-changes.md#review-write-impact). A field edit can have a lower impact. Review each submitted path and the highest impact of the group before saving. “Needs review” means that an affected setting has no declared reload behavior. Check the consuming service before relying on the new value.
- Numeric drafts use invariant decimal notation. A blank numeric field requests JSON null, while **Remove** removes the property. An incomplete number or ambiguous separator preserves the draft and blocks saving until corrected or undone.
- JSON export/import operates on target JSON and stages changes for normal review. Export defaults the editable author field to the current caller's name, or leaves it empty for an unnamed caller. Treat this field as package metadata, never as proof of identity. Shareable packages skip sensitive fields; explicitly including sensitive data requires deliberate selection.
- In Sources, trace contested keys to see the winner and any ancestor barrier. Keys without a matching schema node are unmanaged even inside a registered section. Their values require `Configuration.ViewSensitive`.
- Snapshot support in Storage requires host opt-in through `UseSnapshots` for activation.
- Before purging a locally unregistered document, confirm permanent retirement on every host. Enter the exact key. Recheck the version after a conflict. Never reuse purged keys.
- Debug search and copy exclude [explicitly marked values](options-and-validation.md#declare-options-and-rules) even after reveal. Unmarked values, including entries outside registered definitions, can contain credentials. Review the output before sharing.
- Runtime validation and reload status are independent observations. Refresh after a missed notification. The host application can estimate which services use a definition from its deployment topology.
- The [snapshot policy](runtime-changes.md#capture-and-restore-snapshots) controls the Snapshots tab and whether the newest snapshot can be deleted. Link to a specific pair with `/configuration/history?view=snapshots&originId=12&targetId=15`. The order is significant. If either requested ID is outside the newest 200 retained snapshots, select another pair. The page leaves the comparison empty and explains why. Restore preview compares a snapshot with current raw targets, distinguishes absent documents from explicit JSON null and lists skipped definitions.

See [runtime changes](runtime-changes.md) for Facade APIs and [bootstrap and stores](bootstrap-and-stores.md) for write ownership and Manual mode.

## Agent access

The `configuration.state` destination accepts a definition key, path and search. For `configuration.history`, pass a mutation group ID and optional inclusive calendar dates. A change group identifies historical evidence. Read definition state separately for the effective value.

When using `$monica-infra-ai`, select framework tools with `tools.IncludeFrameworkTools(ConfigurationPermissions.Group)`. The `configuration` source covers inspection, history, diagnostics and reload. The same facade checks apply to an agent. Decide whether the caller should have `Configuration.ViewSensitive` before exposing results. Excluding tools classified as sensitive leaves the original return policy of other methods intact.
