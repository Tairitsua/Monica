# Compose the shell and protect feature pages

The default Shell is optional. For foundation-only or business-application composition without the built-in shell chrome, use [application hosting](application-hosting.md).

## Register the shell and feature UI modules

Register `AddUIShell()` and feature UI modules inside `builder.AddMonica(...)`, then complete the web host lifecycle with `app.UseMonica()` and `app.MapMonica()`:

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.UI.Shell.Models;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.AddUIShell(options =>
    {
        options.OperationalPageAccess.AuthorizationPolicy = "OperationsViewer";
        options.DefaultNavigationLayout = ShellNavigationLayout.Sidebar;
    });
    monica.AddModuleSystemUI();
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

- Many feature UI modules declare their own shell dependency; call `AddUIShell(...)` explicitly when setting host-wide options. Always register the underlying capability module alongside its UI module.
- `ModuleShellUIOption.AppName`, `AppId`, and `AppVersion` override the host identity shown in the shell.
- `DefaultNavigationLayout` defaults to `ShellNavigationLayout.Sidebar` (`Topbar` is the alternative; `MaxVisibleCategories` defaults to `10`). Browser preferences saved under `mo:shell:preferences` override host defaults after interactive render.
- `EnableNavBarSearch` defaults to `true` (Ctrl/Cmd+K registered-page palette). Set `false` to disable, or configure `NavBarSearchAction` to substitute a host-owned callback. Search is a navigation aid, never an authorization gate.

## Runtime focus mode and home destination

Alt+Shift+F or the toolbar toggles focus without remounting the page. Overrides are circuit-local, scoped per UI module contribution (all pages registered by one `ConfigureNavigation` owner share a scope, or pass an explicit `focusScope` to unify companion modules across one workbench or isolate a single page; unregistered host pages scope by component type), and not stored in Shell preferences. Register `defaultFocusMode: true` for a default-focus page; dispose the `ShellState.RegisterFocusModeExitOwner()` token when a page-owned exit retires. `AddUIHost()` alone retains its body layout.

`AddUIShell()` needs only `Monica.UI`. Reference `Monica.Core.UI` for the optional module system, dependency injection, execution pipeline, observable instance and system information workbenches.

The Shell brand prefers an explicit `ModuleShellUIOption.HomeRoute`, then an enabled, authorized concrete page registered with `homePriority` via `RegisterPage` or `RegisterLocalizedPage` (lower wins; `null` opts out), then an active root route. `AddSystemInfoUI()` registers `/system-info` with priority `0`. A host without any of these displays a static brand. Page navigation uses the same home link, including on the home page itself.

Recovery links can choose the first authorized concrete navigation entry in hierarchy order after excluding the current page and its aliases. `AddUIShell(...).MapRootToHome()` opts into a root redirect that uses this navigation fallback when neither a configured home nor an eligible priority page is available.

## Operational page access and error boundaries

| Setting / State | Behavior |
| --- | --- |
| `OperationalPageAccess.AuthorizationPolicy` | Operational pages are accessible by default in Development. Outside Development, an unset policy **denies access** unless an individual page declares an override. Register the named ASP.NET Core policy on the host. |
| `OperationalPageAccess.BypassAuthorization` | Bypasses operational page checks in **every** environment; use only on explicitly trusted diagnostic hosts. Independent of the [application debug policy](../../monica-infra-hosting/references/debug-mode.md). |
| Denied / NotFound / Error pages | `PageRouteView` checks component admission (`IPageCatalog.IsComponentEnabled(Type)`) and page access before initializing the destination (hiding a nav link is not authorization) and resolves recovery through an authorized explicit return attribute or the Shell home resolver. Denial suppresses focus mode so navigation remains reachable. HTTP endpoint mapping suppresses disabled component routes; the routed view evaluates page authorization. Detailed local diagnostics show only when the host environment is Development. |
| `PageRouteView` `RouteData` | Publishes changing `RouteData` as a `[CascadingParameter]` only after access succeeds so multi-route pages observe route transitions cleanly. |

For HTTP diagnostics, `OperationalPageAccessEvaluator.EvaluateAsync(ClaimsPrincipal, policyOverride, cancellationToken)` shares fail-closed policy evaluation with circuit-based `IsAuthorizedAsync`.

## Contribute module navigation and routes

UI modules register categories and pages during `Describe(ModuleDescriptor module)` via `ModuleShellUIOption.ConfigureNavigation(...)` (`RegisterPage` / `RegisterLocalizedPage` / `RegisterCategory` / `RegisterLocalizedCategory`):

```csharp
module.Require<ModuleLocalization, ModuleLocalizationOption>(
    static options => options.AddResource<ExampleResource>());
module.Require<ModuleShellUI, ModuleShellUIOption>(static options =>
    options.ConfigureNavigation(static registry =>
    {
        var diagnostics = registry.RegisterLocalizedCategory<ExampleResource>(
            "example.diagnostics",
            "Navigation:Diagnostics",
            order: 20,
            parentId: BuiltInNavigationCategoryIds.Platform,
            icon: MoIcons.Cube,
            descriptionKey: "Navigation:DiagnosticsDescription");
        registry.RegisterLocalizedPage<ExampleDiagnosticsPage, ExampleResource>(
            "/example-diagnostics",
            "Navigation:Overview",
            icon: MoIcons.Server,
            categoryId: diagnostics,
            addToNav: true,
            navOrder: 10,
            accessPolicyType: typeof(ExampleDiagnosticsAccessPolicy),
            descriptionKey: "Navigation:OverviewDescription");
    }));
```

- Contributions are startup-only and seal during endpoint configuration; duplicate routes, unknown categories, cycles, or late registrations fail startup.
- Keep category and route IDs stable independently of translated labels. The shell prunes categories containing no authorized destinations. For routes that work via in-app navigation but 404 on refresh, see [routing and refresh](troubleshooting/routing-and-refresh.md).
- For shared navigation chrome (`MoWorkbenchNavigation`), modal headings (`MoDialogHeading`), side sheets (`MoSideSheet`), and cursor menus (`MoContextMenu`), see `$monica-ui-components` (`references/visual-components.md`).

## Module System workbench

`AddModuleSystemUI()` exposes five sections under `/module-system-dashboard` (Overview, Performance, Modules, Dependencies, Discovery) protected by the operational page access policy:

- Refresh reads the startup composition snapshot and `ModuleDiagnosticsFacade.GetResourceActivations()` without rerunning callbacks or rescanning assemblies.
- Resource activation records show `Manual`/`Disabled` resources by default (toggle `All` for `Automatic`) and describe startup admission only, not runtime readiness; see [host composition](../../monica-infra-hosting/references/host-composition.md).
- Baseline export/import (up to 10 MiB JSON) compares startup timing within the page session without exporting option values, assembly paths, or stack traces.
- For Service Discovery diagnostics UI (`AddServiceDiscoveryUI()`), see `$monica-infra-hosting` (`references/service-discovery-workbench.md`).
