# Configuration operator workbench

`monica.AddConfigurationUI()` adds the Configuration management workspaces along with Shell and Localization dependencies. Complete a web host with `app.UseMonica()` and `app.MapMonica()`.

## Register the workbench and control access

```csharp
builder.AddMonica(monica => monica.AddConfigurationUI());
```

The six Configuration pages register with the Shell without a page access policy. The Shell's `OperationalPageAccess.AuthorizationPolicy` therefore does not restrict these pages, including outside Development. Before exposing the workbench, verify that the host's own authorization protects direct navigation and the administrative operations it exposes. Sensitive-value masking controls what an admitted user sees.

| Option | Default | Effect |
| --- | --- | --- |
| `ShowSensitiveValues` | `false` | Keeps sensitive values masked. Enabling it reveals values across editors, previews, history, source diagnostics and exports for the whole host. |
| `EnableAffectedServiceConfirmation` | `true` | Adds a point-in-time affected-service confirmation step during shared-store saves. This cannot establish live replica adoption. |

## Workspaces and routes

| Route | Purpose |
| --- | --- |
| `/configuration/state` | Inspect definitions, validation/reload gates, stage Managed edits, and run reviewed saves. |
| `/configuration/sources` | Inspect runtime provider precedence, shadowed values, and physical JSON files. |
| `/configuration/storage` | Inspect registered stores (grouped by `StoreKey`), capabilities, and change notifiers. |
| `/configuration/history` | Browse audited mutations and groups and trigger reviewed rollbacks. |
| `/configuration/versions` | Browse and compare up to 200 unified-version captures and run unified rollbacks. |
| `/configuration/debug` | Inspect the raw Microsoft configuration debug view with heuristic credential masking. |

## Diagnostic semantics to keep straight

- **Startup definitions are read-only:** `/configuration/state` shows the frozen running value beside the current deployment candidate and restart status; Startup definitions have no managed editing, history, or import/export.
- **Manual missing documents:** labeled **Temporary · not persisted** with no stored version until the deployed owner creates the document.
- **Three independent gates:** source validation, observed default-options attempts, and runtime reload status are tracked separately—an unobserved options attempt is not a passing check.
- **Storage & notifier flags:** indicate registered capabilities and recorded in-process operations, not live health probes or delivery guarantees.
- **Versions & Debug caveats:** `/configuration/versions` lists at most 200 newest saved captures (latest capture is not proof of runtime adoption). `/configuration/debug` applies heuristic masking when `ShowSensitiveValues` is `false`; use `ShowSensitiveValues` carefully and review [runtime changes](runtime-changes.md) before mutating or rolling back values.
