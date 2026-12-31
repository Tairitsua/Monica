# Compose the shell and protect feature pages

Use [application hosting](application-hosting.md) to register Product pages or run a Console workbench without the optional navigation Shell.

## Register the shell and feature UI modules

`AddUIShell()` requires only `Monica.UI.Console`. This example adds the module system workbench from `Monica.Core.UI` and assumes the host configures authentication for its users.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.UI.Shell.Models;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.AddUIShell(options =>
    {
        options.DefaultNavigationLayout = ShellNavigationLayout.Sidebar;
    });
    monica.AddModuleSystemUI();
    monica.AddAuthorization(a => a.For(ModuleSystemPermissions.View, ModuleSystemPermissions.ViewCatalog)
        .RequireAuthenticated());
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

- Workbenches request `ModuleUIConsole` and can run with a body-only layout. Call `AddUIShell(...)` once to add navigation and home resolution. Keep each capability’s own registration prerequisites.
- `ModuleShellUIOption.AppName`, `AppId`, and `AppVersion` override the brand shown in the Shell. Workbench identity and exports use the application configured through `ConfigureApplication`.
- `DefaultNavigationLayout` defaults to `ShellNavigationLayout.Sidebar` (`Topbar` is the alternative; `MaxVisibleCategories` defaults to `10`). Browser preferences saved under `mo:shell:preferences` override host defaults after interactive render.
- `EnableNavBarSearch` defaults to `true` (Ctrl/Cmd+K registered-page palette). Set `false` to disable, or configure `NavBarSearchAction` to substitute a host-owned callback. Search is a navigation aid, never an authorization gate.
- Assign `UserProfileAction`, `UserSettingsAction`, `UserLogoutAction` or `NavBarNotificationsAction` to expose each corresponding command. With no account commands, the Shell omits the account menu. Its label uses the authenticated name or a localized account label. The host owns each command and checks access when handling it.

## Runtime focus mode and home destination

The toolbar or Alt+Shift+F toggles focus without remounting. Circuit-local overrides default to the contributing module's scope or, for host registrations, `PrimaryRoute` or the component's full name. Set `FocusScope` to share overrides across modules or isolate a page. Set `DefaultFocusMode = true` to start focused.

Show page-owned focus controls only when `[CascadingParameter] ShellState? Shell` is present. Mark the exit button with `data-mo-toggle-focus` and `aria-keyshortcuts="Alt+Shift+F"`. Dispose the `ShellState.RegisterFocusModeExitOwner()` token when the button retires. Use `PagePresentation.ResolveHomeAsync` for a home link.

`ShellHomeResolver` prefers an explicit `ModuleShellUIOption.HomeRoute`, then the first authorized page in ascending `HomePriority` order, then an active GET `/` endpoint. Set `HomePriority` on the page registration when its `PrimaryRoute` is concrete. The default `null` opts out. `AddSystemInfoUI()` registers `/runtime` with priority `0`. A host without any of these displays a static brand. Page navigation uses the same home link, including on the home page itself.

`[RouteAccessReturn]` offers a registered, concrete recovery route only after authorization. The Shell can fall back to the first authorized navigation entry in hierarchy order after excluding the current page and its aliases. `AddUIShell(...).MapRootToHome()` opts into a root redirect that uses this navigation fallback when neither a configured home nor an eligible priority page is available.

## Operational page access and error boundaries

On a [Product page](application-hosting.md#register-a-product-assembly), use `@attribute [RequirePermission("Orders.View")]` from `Monica.Core.Authorization` or a native policy such as `@attribute [Authorize(Policy = "Editors")]`. Use a permission that needs no resource. Declare it and protect server operations independently in `$monica-infra-web` → `references/access-control.md#declare-and-enforce-a-permission`.

Console registrations can also set `PageRegistration.RequiredPermissions`. Every listed grant must pass for every alias, including pages marked `[AllowAnonymous]`. Combining the attributes `[AllowAnonymous]` and `[RequirePermission]` on an HTTP endpoint fails startup. Give independently protected destinations separate components.

`PageRouteView` checks admission before instantiating a page or publishing route data. Disabled components yield NotFound. The following rules apply with or without a Shell.

- HTTP entry uses ASP.NET Core middleware. The interactive router combines inherited `[Authorize]`, `[RequirePermission]` and native requirement attributes against the live circuit principal. An unannotated route uses the host fallback policy. `[AllowAnonymous]` skips this policy layer. HTTP authentication schemes cannot be selected inside an existing circuit, so scheme-specific policies deny interactive entry.
- Check optional destinations with `IPageAccess.IsRegisteredRouteAuthorizedAsync` using the exact route template. The shared runtime navigation applies this check to system information, host and role health, instances and retained exceptions. Register each desired module and grant its page permission independently. Stack viewers also require `StackTrace.View` even when the enclosing workbench is accessible.
- A matched page provides [Blazor `RouteData`](https://learn.microsoft.com/en-us/aspnet/core/blazor/security/?view=aspnetcore-10.0#resource-authorization) to the policy. A navigation or recovery check has no matched route resource. Design policies to handle these contexts and the HTTP resource explicitly. Keep operation authorization on the server.

Listing an undeclared permission or one that requires a resource in `RequiredPermissions` fails startup. A declared permission without a host rule denies access in every environment. A denied interactive visit shows a sign-in prompt or a forbidden message. Development can also identify an unconfigured permission. Debug mode never grants access.

After `app.MapMonica()`, resolve `PageDiagnostics` from `Monica.UI.Routing` and call `ExplainPage(typeof(ReportsPage))`. This shows the document, enablement, declared templates, navigation, compiled permissions and inherited authorization attributes. Only module-owned registrations carry an `OwnerModuleId`. For the current caller's decision, inject the scoped `IPageAccess` from `Monica.UI.Authorization`. A failed policy or permission check denies access. Provider exceptions produce a warning with the component and exception type, without route values or exception messages. Both services work without the Shell.

| Access check | `IPageAccess` method |
| --- | --- |
| Known component | `IsAuthorizedAsync<TPage>()` or `EvaluatePageAsync(Type, …)` for preflight status |
| Optional Console link | `IsRegisteredRouteAuthorizedAsync` with an exact registered template. Missing templates return `false`. |
| Menu or search | `GetAuthorizedNavigationAsync(ct)` preserves catalog order and checks each component once per read. Recheck the selected `NavigationItem` or `PageDefinition` with `IsAuthorizedAsync` before navigating. |
| Matched route | `EvaluateRouteAsync(RouteData, …)` supplies the route resource. |

Import `Monica.UI.Authorization` for conditional content in an interactive component. The example uses the page’s localizer `L`.

```razor
<MoAuthorize Permission="Orders.Delete" Resource="@order" Context="access">
    <Authorized><button type="button" @onclick="DeleteAsync">@L["Orders:Delete"]</button></Authorized>
    <NotAuthorized>@L[$"Orders:Access:{access.Availability}"]</NotAuthorized>
    <Checking>@L["Orders:CheckingAccess"]</Checking>
</MoAuthorize>
```

On success, `Authorized` takes precedence over the default child fragment. The component reevaluates when parameters or authentication state change. `MoAuthorizeContext` exposes `IsAllowed`, `Availability` and nullable `Decision`. A decision awaiting a mandatory resource yields `RequiresResource` with no decision. An explicit denial or an unconfigured permission yields `Denied` with its reason even before selection. Use scoped `PermissionViewState.EvaluateBatchAsync` for multiple controls with one caller snapshot. Refresh after changes and enforce each server operation independently.

## Distinguish service rules from personal access

The Shell account menu opens **My access** for the current principal. It lists allowed actions and can direct users to authorized pages for resource selection. Catalog readers also see restricted actions. Full access requires every declared permission to be allowed and at least one declaration.

`AddModuleSystemUI()` contributes the [service permission catalog](../../monica-infra-hosting/references/host-composition.md#module-system-workbench) under Platform. Open `/permissions?inspect=JobScheduler.Trigger` to inspect a startup rule. Executing the operation requires a separate check.

## Name and link Console workbenches

Centralize built-in templates in `Monica.UI.Routing.WorkbenchRoutes` (UI.Host). Register and authorize each feature independently. Applications and extensions own their routes.

- Choose a short lowercase noun per workbench. Omit `/ui`, `-monitor`, `-manage` and `-dashboard`. Reserve the prefix for the overview.
- Use subpaths and separately escaped keys for destinations (`/jobs/catalog/{OwnerKey}/{JobKey}`). Keep filters and views in the query (`/discovery?view=atlas`).
- Preserve APIs, hubs and probes. `GET /channels` and `GET /ai/providers` serve data. Use `/channels/status` for channels, `/ai/models` for providers and `WorkbenchRoutes.AITools` (`/ai/tools`) for the tool directory.
- Declare `@attribute [Route(WorkbenchRoutes.RuntimeRoles)]`. Check links with `await Access.IsRegisteredRouteAuthorizedAsync(WorkbenchRoutes.RuntimeRoles)`. Render `href="@WorkbenchRoutes.RuntimeRoles.TrimStart('/')"` for mounted hosts.
- Retire obsolete UI paths without aliases or redirects. Update consumers, examples and guidance. Reference UI projects from `Test.Monica.UI` for `WorkbenchRouteTests`. Check refresh, denied and absent destinations.

Group by task with `BuiltInNavigationCategoryIds`.

| Category | Workbenches |
| --- | --- |
| Operations | `Runtime` groups system, health, roles, instances and exceptions. Jobs, discovery, Kubernetes, Git, files and terminal. |
| Diagnostics | Logs, telemetry, memory, execution timing and pipelines. |
| Infrastructure | Repositories, state, leases, seeders, channels, events, Kafka and SignalR. |
| Platform | Modules, configuration, DI and building blocks including enums. |
| Intelligence | Chat, models, agent capabilities and MCP under `AI`. |
| Documentation | Markdown and OpenAPI. |

## Contribute module navigation and routes

Contribute pages and categories in `Describe(ModuleDescriptor module)`, importing `Monica.UI.Routing` and `Monica.UI.Icons`. This extension component declares `@page "/example/diagnostics"` and its module declares the operational permission `Example.View`.

```csharp
module.Require<ModuleLocalization, ModuleLocalizationOption>(
    static options => options.AddResource<ExampleResource>());
module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static options =>
    options.ConfigureNavigation(static registry =>
    {
        var diagnostics = registry.RegisterLocalizedCategory<ExampleResource>(
            "example.diagnostics",
            "Navigation:Diagnostics",
            order: 20,
            parentId: BuiltInNavigationCategoryIds.Diagnostics,
            icon: MoIcons.Cube,
            descriptionKey: "Navigation:DiagnosticsDescription");
        registry.AddPage<ExampleDiagnosticsPage>(new()
        {
            Title = UIRegistryText.Localized<ExampleResource>("Navigation:Overview"),
            Description = UIRegistryText.Localized<ExampleResource>("Navigation:OverviewDescription"),
            RequiredPermissions = ["Example.View"],
            Navigation = [new(diagnostics, MoIcons.Server, 10)]
        });
    }));
```

- Register each component once. Its `PageDefinition` records `OwnerModuleType` and the `RouteTemplates` declared on it. Exactly one concrete template becomes `PrimaryRoute` by default. For multiple concrete routes, set `PrimaryRoute` when home or a default link needs it. `Href` is null without it.
- Omit `Navigation` for hidden pages. Each entry uses the primary route or an explicit concrete `Route` on that component. Each route may appear once per category. Use `Route` for app-relative links under a path base and `Href` for the slash-prefixed path. It can override `Title` and `Description`. Use `UIRegistryText.Literal` for fixed text. The Shell prunes categories without authorized entries.
- The host skips disabled modules' callbacks and seals the catalog during endpoint configuration. Duplicate components or shared templates, invalid destinations or categories, and unregistered resources fail startup. Use `IPageCatalog.GetRegisteredPages()` for the complete Console list or `TryGetRegisteredPage` by type or exact normalized template.
- See [routing and refresh](troubleshooting/routing-and-refresh.md) for direct-access failures and `$monica-ui-components` → `references/visual-components.md` for shared controls.

For module, DI and system snapshots use `$monica-infra-hosting`; for plan evidence use `$monica-infra-execution` → `references/execution-pipeline.md`; for monitored objects use `$monica-infra-observability` → `references/observable-instances.md`.
