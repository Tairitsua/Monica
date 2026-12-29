# System information

Grant `SystemInfo.View` for the workbench and ordinary system summary. The scoped `SystemInfoFacade.GetSensitiveSnapshotAsync()`, machine identity, paths, addresses and private shortcuts require `SystemInfo.ViewSensitive`. The workbench restart action requires both `EnableSelfRestartAction` and `SystemInfo.Restart`.

Reference `Monica.Core.UI` and register `monica.AddSystemInfoUI()` inside `builder.AddMonica(...)` to expose `/runtime` in Console. `monica.AddUIShell()` is optional. Secure this workbench at the host boundary (`$monica-infra-ui`, `references/shell-and-access.md`).

To make the workbench the landing page, import `Monica.UI.Routing` and call `monica.AddUIHost().AddRouteRedirect("/", WorkbenchRoutes.Runtime)`. The redirect works independently of Shell. Reserve `/` for this redirect only if the host has no home page there.

## Configure links and optional self-restart

- For public navigation, set `monica.AddSystemInfoUI(o => o.PageShortcuts = [WorkbenchRoutes.JobExecutions])`. The default is empty. Each shortcut selects a Console navigation item by its concrete route, so use the intended item's route when a page has multiple aliases. The page shows authorized items in the configured order and reuses their localized labels and icons. It checks access on load and refresh.
- Reserve `CustomLinks` and `ResolveCustomLinks` for private URLs. They require `SystemInfo.ViewSensitive`. A shortcut with a user name or password offers explicit copy actions. The values stay out of page markup and are sent to the browser on copy. Use `AddSwaggerLink()` or a path without a leading slash for an app-relative link. A leading slash targets the site root. Ordinary summaries leave process ID, machine name, user and directory fields null.
- **Opt-in self-restart:** call `EnableSelfRestartAction(...)` only when an external supervisor (such as Kubernetes or systemd) restarts the process. It exposes a confirmation-gated delayed graceful shutdown; do not enable or trigger it merely to inspect the UI.

## Interpreting snapshot and role evidence

- Opening the page or refreshing captures a host snapshot. The clock estimates uptime between captures and leaves the working set and other readings unchanged. Select the capture time to see uptime at that instant. Both readings show `HH:mm:ss` and show a day count after each complete 24 hours.
- The startup and running intervals use independent scales. Select a milestone to compare timestamps. Hatching marks elapsed time after capture and reserves a minimum visible width. Read the cursor value for the exact interval.
- Startup timing measures the interval from the optional Monica startup marker to `ApplicationStarted`. Use [health checks](../../monica-infra-observability/references/health-checks.md) for readiness. The artifact timestamp records the last file write.
- The host Clock policy controls displayed timestamps. See `$monica-ui-components` → `references/time-display.md`.
- With an application model and sensitive access, inspect local assignments and follow authorized links to role health. A confirmed graceful shutdown affects all roles on this process. The external supervisor determines whether it starts again.
