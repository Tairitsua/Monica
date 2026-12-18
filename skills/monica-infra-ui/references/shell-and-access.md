# Compose the shell and protect feature pages

The default Shell is optional. For foundation-only or business-application composition without the built-in shell chrome, use [application hosting](application-hosting.md).

## Register the shell and feature UI modules

Use `Monica.UI.Console` for the Console and optional Shell. The example also references `Monica.Core.UI` for its diagnostic page. Register `AddUIShell()` and feature UI modules inside `builder.AddMonica(...)`, then complete the web host lifecycle with `app.UseMonica()` and `app.MapMonica()`:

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

- UI workbenches request `ModuleUIConsole`. This enables the Console document, the shared page catalog, themes, dialogs and Clock. A workbench can run alone with a body-only layout. Call `AddUIShell(...)` once to add navigation and the home resolver. Keep each capability’s own registration prerequisites.
- `ModuleShellUIOption.AppName`, `AppId`, and `AppVersion` override the brand shown in the Shell. Workbench identity and exports use the application configured through `ConfigureApplication`.
- `DefaultNavigationLayout` defaults to `ShellNavigationLayout.Sidebar` (`Topbar` is the alternative; `MaxVisibleCategories` defaults to `10`). Browser preferences saved under `mo:shell:preferences` override host defaults after interactive render.
- `EnableNavBarSearch` defaults to `true` (Ctrl/Cmd+K registered-page palette). Set `false` to disable, or configure `NavBarSearchAction` to substitute a host-owned callback. Search is a navigation aid, never an authorization gate.
- Assign `UserProfileAction`, `UserSettingsAction`, `UserLogoutAction` or `NavBarNotificationsAction` to expose each corresponding command. With no account commands, the Shell omits the account menu. Its label uses the authenticated name or a localized account label. The host owns each command and checks access when handling it.

Desktop category panels are non-modal. Escape returns to the rail, and moving focus outside closes the panel. The mobile drawer uses a native modal and returns focus to its trigger. Topbar hover previews preserve keyboard focus. Click or press ArrowDown to focus a destination, then Escape to return. A destination remains a native link, including when it already represents the current page.

## Runtime focus mode and home destination

The toolbar or Alt+Shift+F toggles focus without remounting. Circuit-local overrides default to the contributing module's scope or, for host registrations, `PrimaryRoute` or the component's full name. Set `FocusScope` to share overrides across modules or isolate a page. Set `DefaultFocusMode = true` to start focused.

Show page-owned focus controls only when `[CascadingParameter] ShellState? Shell` is present. Mark the exit button with `data-mo-toggle-focus` and `aria-keyshortcuts="Alt+Shift+F"`. Dispose the `ShellState.RegisterFocusModeExitOwner()` token when the button retires. Use `PagePresentation.ResolveHomeAsync` for a home link.

`AddUIShell()` needs only `Monica.UI.Console`. Reference `Monica.Core.UI` for the optional module system, dependency injection, execution pipeline, observable instance and system information workbenches.

`ShellHomeResolver` prefers an explicit `ModuleShellUIOption.HomeRoute`, then the first authorized page in ascending `HomePriority` order, then an active GET `/` endpoint. Set `HomePriority` on the page registration when its `PrimaryRoute` is concrete. The default `null` opts out. `AddSystemInfoUI()` registers `/system-info` with priority `0`. A host without any of these displays a static brand. Page navigation uses the same home link, including on the home page itself.

`[RouteAccessReturn]` offers a registered, concrete recovery route only after authorization. The Shell can fall back to the first authorized navigation entry in hierarchy order after excluding the current page and its aliases. `AddUIShell(...).MapRootToHome()` opts into a root redirect that uses this navigation fallback when neither a configured home nor an eligible priority page is available.

## Operational page access and error boundaries

After `app.MapMonica()`, resolve `PageDiagnostics` from `Monica.UI.Shell.Support` and call `ExplainPage(typeof(ReportsPage))` to inspect admission, declared templates, navigation, compiled permissions and inherited authorization attributes. `ModuleUIHost` provides this read without the Shell. For a registered Console page, get its `ComponentType` from `IPageCatalog.TryGetRegisteredPage(routeTemplate, out var page)` or `GetRegisteredPages()`. Only module-owned registrations carry an `OwnerModuleId`. An unregistered component can still declare routes. Use `PageAccessEvaluator` for the current caller's decision.

Set `RequiredPermissions` to declared grants that the host can check without a resource. Every grant must pass for every alias, including pages marked `[AllowAnonymous]`. Give independently protected destinations separate components. Check permissions for server operations and shared viewers independently of page admission. See `$monica-infra-web` → `references/access-control.md` for host authentication and policies.

`PageRouteView` checks admission before instantiating a page or publishing route data. Disabled components yield NotFound. The following rules apply with or without a Shell.

- HTTP entry uses ASP.NET Core middleware. The interactive router combines inherited `[Authorize]`, `[RequirePermission]` and native requirement attributes against the live circuit principal. An unannotated route uses the host fallback policy. `[AllowAnonymous]` skips this policy layer. HTTP authentication schemes cannot be selected inside an existing circuit, so scheme-specific policies deny interactive entry.
- A matched page provides [Blazor `RouteData`](https://learn.microsoft.com/en-us/aspnet/core/blazor/security/?view=aspnetcore-10.0#resource-authorization) to the policy. A navigation or recovery check has no matched route resource. Design policies to handle these contexts and the HTTP resource explicitly. Keep operation authorization on the server.

A denied interactive visit shows a sign-in prompt for an unauthenticated caller or an access error for a forbidden operation. Development can also show missing configuration for catalog permissions. Debug mode never grants access.

Use `PageAccessEvaluator.IsAuthorizedAsync<TPage>` for known components and `IsRegisteredRouteAuthorizedAsync` for optional cross-module links by exact template. Unregistered templates return `false`. For a menu or search index, call `GetAuthorizedNavigationAsync(ct)` on the evaluator to preserve catalog order and check each component once per read. Recheck the selected `NavigationItem` or `PageDefinition` with `IsAuthorizedAsync` before navigating. Use `EvaluatePageAsync(Type, …)` for preflight status and `EvaluateRouteAsync(RouteData, …)` for matched-route admission.

Import `Monica.UI.Authorization` for conditional content in an interactive component.

```razor
<MoAuthorize Permission="Orders.Delete" Resource="@order" Context="access">
    <Authorized><button @onclick="DeleteAsync">Delete</button></Authorized>
    <NotAuthorized>@access.Availability</NotAuthorized>
    <Checking>Checking access…</Checking>
</MoAuthorize>
```

The default child fragment also renders on success. The component reevaluates when parameters or authentication state change. `MoAuthorizeContext` exposes `IsAllowed`, `Availability` and nullable `Decision`. A decision awaiting a mandatory resource yields `RequiresResource` with no decision. An explicit denial or an unconfigured permission yields `Denied` with its reason even before selection. Use scoped `PermissionViewState.EvaluateBatchAsync` for multiple controls with one caller snapshot. Refresh after changes and enforce each server operation independently.

## Contribute module navigation and routes

Contribute pages and categories in `Describe(ModuleDescriptor module)`, importing `Monica.UI.Shell.Models` and `Monica.UI.Icons`. This component declares `@page "/example-diagnostics"` and its module declares the operational permission `Example.View`.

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
            parentId: BuiltInNavigationCategoryIds.Platform,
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
- The host skips disabled modules' callbacks and seals the catalog during endpoint configuration. Duplicate components or shared templates, invalid destinations or categories, undeclared or resource-required permissions, and unregistered resources fail startup. Look up pages through `IPageCatalog.TryGetRegisteredPage` by type or exact normalized template.
- See [routing and refresh](troubleshooting/routing-and-refresh.md) for direct-access failures and `$monica-ui-components` → `references/visual-components.md` for shared controls.

For module, DI and system snapshots use `$monica-infra-hosting`; for plan evidence use `$monica-infra-execution` → `references/execution-pipeline.md`; for monitored objects use `$monica-infra-observability` → `references/observable-instances.md`.
