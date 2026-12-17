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

Alt+Shift+F or the toolbar toggles focus without remounting the page. Overrides are circuit-local, scoped per contributing UI module (all pages registered by one module's `ConfigureNavigation` contribution share that module's scope regardless of where the delegate method is defined, host-level contributions without an explicit `focusScope` scope per route, or pass an explicit `focusScope` to unify companion modules across one workbench or isolate a single page; unregistered host pages scope by component type), and not stored in Shell preferences. Register `defaultFocusMode: true` for a default-focus page. Read `[CascadingParameter] ShellState? Shell` and only show focus controls when present. Mark a page-owned exit button with `data-mo-toggle-focus` and `aria-keyshortcuts="Alt+Shift+F"`. The document forwards the shortcut to the active button, skipping composition, repeats and open modals. Dispose the `ShellState.RegisterFocusModeExitOwner()` token when the exit retires. Use the optional `PagePresentation.ResolveHomeAsync` for a home link. `AddUIHost()` alone retains its body layout.

`AddUIShell()` needs only `Monica.UI.Console`. Reference `Monica.Core.UI` for the optional module system, dependency injection, execution pipeline, observable instance and system information workbenches.

`ShellHomeResolver` prefers an explicit `ModuleShellUIOption.HomeRoute`, then the first authorized concrete registered page in ascending `PageDefinition.HomePriority` order, then an active GET `/` endpoint. Supply `homePriority` through `RegisterPage` or `RegisterLocalizedPage`; `null` opts out and parameterized routes are skipped. `AddSystemInfoUI()` registers `/system-info` with priority `0`. A host without any of these displays a static brand. Page navigation uses the same home link, including on the home page itself.

Recovery links can choose the first authorized concrete navigation entry in hierarchy order after excluding the current page and its aliases. `AddUIShell(...).MapRootToHome()` opts into a root redirect that uses this navigation fallback when neither a configured home nor an eligible priority page is available.

## Operational page access and error boundaries

Use independent grants for each surface. For example, `Utilities.TextTransform` admits the text page while `Utilities.ConnectivityProbe` permits outbound probes. Shared viewers can also require their own permission, such as `StackTrace.View`. The Shell root redirect, host route redirects, Blazor infrastructure and static assets do not grant access to the destination component. Page admission still runs after navigation.

Give each protected page a declared `requiredPermission`. The example requires an authenticated caller and a host authentication scheme. See $monica-infra-web (`references/access-control.md`) for grants, static policies and resource checks. Registering the shell alone leaves pages without a declared permission under host control.

`PageRouteView` checks admission before instantiating a page or publishing route data. Disabled components yield NotFound. The following rules apply with or without a Shell.

- HTTP entry uses ASP.NET Core middleware. The interactive router combines inherited `[Authorize]`, `[RequirePermission]` and native requirement attributes against the live circuit principal. An unannotated route uses the host fallback policy. `[AllowAnonymous]` skips this policy layer. HTTP authentication schemes cannot be selected inside an existing circuit, so scheme-specific policies deny interactive entry.
- A matched page provides [Blazor `RouteData`](https://learn.microsoft.com/en-us/aspnet/core/blazor/security/?view=aspnetcore-10.0#resource-authorization) to the policy. A navigation or recovery check has no matched route resource. Design policies to handle these contexts and the HTTP resource explicitly. Keep operation authorization on the server.
- Every distinct catalog permission on a component's aliases still applies, even with `[AllowAnonymous]`. Use separate components for independent grants. Navigation, home selection and recovery links also check access. See `$monica-infra-hosting` (`references/host-composition.md`) for the Module System catalog example.

A denied interactive visit shows a sign-in prompt for an unauthenticated caller or an access error for a forbidden operation. Development can also show missing configuration for catalog permissions. Debug mode never grants access.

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

UI modules register categories and pages during `Describe(ModuleDescriptor module)` via `ModuleUIConsoleOption.ConfigureNavigation(...)` (`RegisterPage` / `RegisterLocalizedPage` / `RegisterCategory` / `RegisterLocalizedCategory`):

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
        registry.RegisterLocalizedPage<ExampleDiagnosticsPage, ExampleResource>(
            "/example-diagnostics",
            "Navigation:Overview",
            icon: MoIcons.Server,
            categoryId: diagnostics,
            addToNav: true,
            navOrder: 10,
            requiredPermission: "Example.View",
            descriptionKey: "Navigation:OverviewDescription");
    }));
```

- Contributions are startup-only and seal during endpoint configuration; duplicate routes, unknown categories, cycles, or late registrations fail startup.
- Keep category and route IDs stable independently of translated labels. The shell prunes categories containing no authorized destinations. For routes that work via in-app navigation but 404 on refresh, see [routing and refresh](troubleshooting/routing-and-refresh.md).
- For shared navigation chrome (`MoWorkbenchNavigation`), modal headings (`MoDialogHeading`), side sheets (`MoSideSheet`), and cursor menus (`MoContextMenu`), see `$monica-ui-components` (`references/visual-components.md`).

For module, DI and system snapshots use `$monica-infra-hosting`; for plan evidence use `$monica-infra-execution` → `references/execution-pipeline.md`; for monitored objects use `$monica-infra-observability` → `references/observable-instances.md`.
