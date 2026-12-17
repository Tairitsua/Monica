# Configuration operator workbench

`monica.AddConfigurationUI()` (package `Monica.Configuration.UI`) registers the Configuration workspaces on the Console surface and supplies their localization resources. Add `monica.AddUIShell()` only if the host needs the shared navigation layout. Complete a web host with `app.UseMonica()` and `app.MapMonica()`.

```csharp
builder.AddMonica(monica => monica.AddConfigurationUI());
```

Configure host rules for the scoped `ConfigurationFacade` and the Console pages. `Configuration.View` permits state, history, version, source inventory, validation and storage inspection. The server withholds sensitive values, raw historical documents and source file paths, including nested source descriptors. Keep source keys and display names safe to share. Add `Configuration.ViewSensitive` for unmasked evidence, debug output, file paths and contents. The debug page is a separate Console component requiring `Configuration.ViewSensitive`. For an optional link to the ordinary state page, check `IsRegisteredRouteAuthorizedAsync("/configuration/state", ct)` on `PageAccessEvaluator`.

Grant `Configuration.Edit` for mutation previews, writes and rollbacks, `Configuration.Reload` for local and broadcast reloads, and `Configuration.Purge` for permanent definition or version deletion. Grant the page read permission separately to operators using the workbench. Grant `DiffHighlightPermissions.View` for highlighted document comparisons and rollback previews. Programmatic configuration stores and binding remain independent of operator permissions.

`EnableAffectedServiceConfirmation` defaults to true and includes the affected logical-service summary in the save review. Publisher evidence is a point-in-time observation.

## Workspaces and routes

| Route | Purpose |
| --- | --- |
| `/configuration/state` | Inspect effective values and the configured target, stage path edits, and review or save drafts. |
| `/configuration/sources` | Inspect provider precedence, shadowed values, and managed JSON file contents. |
| `/configuration/storage` | Inspect Store audit and capability evidence, runtime validation, reload status, and broadcast actions. |
| `/configuration/history` | Browse audited values and groups, view differences, and restore selected paths. |
| `/configuration/versions` | Browse and compare up to 200 saved target-document captures, restore them, or delete saved versions. |
| `/configuration/debug` | Inspect Microsoft configuration debug entries and the raw debug view with credential display masking. |

Use `q` in a state, source, debug, or version URL to share a search. Keep confidential terms out of URLs. In the state catalog, press `/` outside editable fields to focus search, use the arrow keys to highlight a result, and press Enter to inspect it. Enter waits for results matching the typed query. Clearing or replacing the query before results arrive cancels the pending selection. After a result opens, further searches keep the selected editor target. Escape clears the search.

State search matches definition and field metadata. The Values switch includes effective-value search and excludes sensitive fields and sensitive aggregates. Select a definition or logical path using the catalog, search result, or links from another workspace. Values, draft differences, history, and versions mask declared sensitive values; reveal explicitly when required.

## Editing and diagnostics

- Startup displays the frozen actual values beside the current deployment candidate and restart status.
- Managed rows distinguish the effective value and winning provider from the editable raw target. A draft captures the target version or file revision at editing time. Review shows the intended patch, structured validation issues, and target identity. When a target conflicts, reload and discard/review the submitted drafts against the current document.
- Numeric drafts use invariant decimal notation. A blank numeric field requests JSON null, while **Remove** removes the property. An incomplete number or ambiguous separator preserves the draft and blocks saving until corrected or undone.
- JSON export/import operates on target JSON and stages changes for normal review. Export defaults the editable author field to the current caller's name, or leaves it empty for an unnamed caller. Treat this field as package metadata, never as proof of identity. Shareable packages skip sensitive fields; explicitly including sensitive data requires deliberate selection.
- Publication history and publisher observations are available from the definition schema badge. Retired definitions remain inspectable and can be purged through the maintenance preview when Automatic maintenance is enabled.
- Runtime validation and reload status are independent evidence. Numeric runtime/store version comparisons cover definitions assigned to the Monica Store; managed JSON files use their file revisions and the host provider chain. A source conflict or validation failure is reported by the actual write; a committed value with a refresh or notification failure is reported as saved with issues.
- Saved unified versions capture raw target values. Their diffs and rollback previews distinguish absent documents from explicit JSON null and list definitions skipped during restoration.

See [runtime changes](runtime-changes.md) for Facade APIs and [bootstrap and stores](bootstrap-and-stores.md) for write ownership and Manual mode.
