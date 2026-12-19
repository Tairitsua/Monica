# System information

Grant `SystemInfo.View` for the workbench and ordinary system summary. The scoped `SystemInfoFacade.GetSensitiveSnapshotAsync()`, machine identity, paths, addresses and private shortcuts require `SystemInfo.ViewSensitive`. The workbench restart action requires both `EnableSelfRestartAction` and `SystemInfo.Restart`.

Reference `Monica.Core.UI` and register `monica.AddSystemInfoUI()` inside `builder.AddMonica(...)` to expose `/system-info` in Console. `monica.AddUIShell()` is optional. Secure this workbench at the host boundary (`$monica-infra-ui`, `references/shell-and-access.md`).

To make the workbench the landing page, import `Monica.Core.UI.Pages` and call `monica.AddUIHost().AddRouteRedirect("/", SystemInfoPage.PAGE_URL)`. The redirect works independently of Shell. Reserve `/` for this redirect only if the host has no home page there.

## Configure links and optional self-restart

- For public navigation, set `monica.AddSystemInfoUI(o => o.PageShortcuts = ["/job-scheduler/executions"])`. The default is empty. Each shortcut selects a Console navigation item by its concrete route, so use the intended item's route when a page has multiple aliases. The page shows authorized items in the configured order and reuses their localized labels and icons. It checks access on load and refresh.
- Reserve `CustomLinks` and `ResolveCustomLinks` for private URLs. They require `SystemInfo.ViewSensitive`. A shortcut with a user name or password offers explicit copy actions. The values stay out of page markup and are sent to the browser on copy. Use `AddSwaggerLink()` or a path without a leading slash for an app-relative link. A leading slash targets the site root. Ordinary summaries leave process ID, machine name, user and directory fields null.
- **Opt-in self-restart:** call `EnableSelfRestartAction(...)` only when an external supervisor (such as Kubernetes or systemd) restarts the process. It exposes a confirmation-gated delayed graceful shutdown; do not enable or trigger it merely to inspect the UI.

## Interpreting snapshot and role evidence

- **Manual snapshot vs live uptime:** the page captures immutable host-local evidence (identity, runtime/process, environment, listening addresses, executable artifact metadata) on load and manual Refresh. The 1-second clock advances uptime and evidence age only; it does not resample working-set memory.
- **Startup timing vs readiness:** optional startup timing measures time to `ApplicationStarted`, not dependency health; use [health checks](../../monica-infra-observability/references/health-checks.md) for readiness. Artifact timestamps reflect file last-write time, not verified build time.
- **Timestamps:** displayed using the host Clock policy (`$monica-ui-components`, `references/time-display.md`), not the OS local timezone.
- **Role restoration preview:** `/system-info?restore=<roleId>` previews restart impact for an isolated local role (distinguishing frozen Startup config faults from runtime faults). Note that Kubernetes `subPath` volume mounts can keep exposing stale config files across restarts until the pod is recreated.
