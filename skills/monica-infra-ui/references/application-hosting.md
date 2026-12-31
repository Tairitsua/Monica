# UI Foundation and Application Hosting

| Registration | Responsibility |
| --- | --- |
| `AddUIHost()` | Interactive Server documents, static assets, page discovery and access to the current circuit principal from `Monica.UI.Host` |
| `AddUIConsole()` | Enables the Console document on the shared host, with page contributions, time display, browser preferences and theme services |
| `AddUIShell()` | Requires Console and adds navigation, search, home resolution and Shell state |
| `AddApplication()` | Adds local application execution independently of `AddUIHost()` |
| `AddApplicationInvocation()` | Registers the invoker used by generated application clients for local and remote calls |

A module such as `AddSwaggerUI()` composes Console automatically. Authorization and page admission apply equally with or without Shell. Call `AddUIConsole(...)` to configure workbench defaults. Register `AddUIShell()` explicitly for shared navigation.

Use a Web SDK host and a Razor presentation library. For a .NET 10 executable whose components all come from referenced Razor class libraries, including Monica's shared document, set `RequiresAspNetWebAssets` in the executable's `.csproj`. This includes the Blazor startup script during publish even when the executable has no `.razor` file. See the [ASP.NET Core host requirement](https://learn.microsoft.com/aspnet/core/blazor/project-structure?view=aspnetcore-10.0#location-of-the-blazor-script).

```xml
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Product.UI/Product.UI.csproj" />
  </ItemGroup>
</Project>
```

Apply the same property to a diagnostics-only Web host with no Razor files.

## Register a Product assembly

For a Product host that only serves pages, register its presentation assembly and layout directly.

```csharp
builder.AddMonica(monica =>
{
    monica.AddUIHost(options =>
    {
        options.DefaultLayout = typeof(ProductLayout);
        options.AddPageAssembly(typeof(ProductLayout).Assembly);
    });
    monica.AddLocalization(options => options.AddResource<ProductResource>());
});
```

Import `Monica.Modules`, `Monica.Core.Modularity.Extensions` and the product types. Configure authentication and policies in the host. `app.UseMonica()` applies UI Host and Console contributions at `ModuleWebStage.AfterAuthorization`. Call `app.MapMonica()` to map endpoints.

For pages that inject generated application clients, add `monica.AddApplicationInvocation()` inside the callback. This includes application execution. Pages that only need local execution can register `monica.AddApplication()` alongside the host. For placement and credentials see `$monica-infra-execution` → `references/invocation.md#application-hosts-placement-and-authority`.

Verify a real interactive action from the published host. A missing boot script leaves prerendered controls inactive. For script or CSS failures follow [static assets](troubleshooting/static-assets.md). For direct access or refresh failures follow [route diagnosis](troubleshooting/routing-and-refresh.md).

## Product and workbench documents

`AddPageAssembly` enables every routable component in that product assembly for both HTTP and interactive routing. Keep operational pages in separate libraries and [register each component through its workbench module](shell-and-access.md#contribute-module-navigation-and-routes), including hidden pages. Apply page policies to restrict interactive entry. Authorize handlers and data operations independently.

`DefaultLayout` defaults to a body-only layout. A page's `@layout` takes precedence. Enabling the Shell does not change the product layout. Product documents own their own styles, themes and overlays. Crossing between Product and Console loads a new document and starts a new circuit. Switching focus mode inside a workbench preserves the page instance.

For application navigation, use a base-relative `href` or `NavigationManager.NavigateTo(...)`. Internal location-changing handlers can still veto a cross-document visit. A forced document visit such as `target="_top"` relies on the browser’s unload dialog instead. `data-enhance-nav="false"` alone does not opt a link out of the interactive router. A fragment-only move within the same page keeps the draft.

The Console document loads URL filters and same-page detail navigation with or without Shell. `MoQuerySearch` reads the owning path from the host’s `NavigationManager`. For control bindings see `$monica-ui-development` → `references/native-controls.md#compose-url-filters`.

Use `ExcludeFromNotFoundPage("/custom-api")` for a custom API prefix. The host only serves missing-page content for unmatched HTML document visits. Configure local redirects through `AddUIHost().AddRouteRedirect(...)`. For diagnostics follow [application debug policy](../../monica-infra-hosting/references/debug-mode.md).

## Link a page and its selection

Register a typed destination inside `AddUIHost`. The host resolves the owning page and checks access at discovery and on each open. Use `Monica.UI.Routing`. Build a local path and encode opaque values with `UIDestination.Query`.

```csharp
options.AddDestination(UIDestination.Create<OrdersPage, OrderView>("ordering.orders", "Orders",
    view => UIDestination.Query("orders", ("orderId", view.OrderId?.ToString("D"))),
    view => view.OrderId?.ToString("D")));
```

Here `OrderView` is a record with a nullable `Guid? OrderId`. Restore the selection from the query string. For a filter-only link, omit the selection key. For a specific object, return the same key from requested and rendered parameters. Preserve any run or registration identity.

Publish a small `UIPageContext.For("ordering.orders", title, new { orderId })` through `<MoPageContext Value="@context" Outcome="@outcome" />` after loading. For a missing record, keep the requested identity and report `NavigationOutcome.TargetMissing`. Use `Located` only after matching data is visible. Omit the outcome for page context alone. Exclude drafts and private details. The registered page title is the fallback when no component contributes a selection.

A page that can inspect an exact selection in place may pass `TrySelect` to `MoPageContext`. The callback receives validated parameters after the access check. Return `true` only when the page accepts the selection and will publish an outcome for that same key after rendering. Handle repeated requests even if the URL is unchanged. Return `false` for selections that require routing or filter changes.

For a custom document companion, supply `UICompanionHost.LauncherSection` beside search and `CompactLauncherSection` for focus mode. Both open the same `PanelSection`. Setting `EnableNavBarSearch` to `false` leaves the companion available.

To offer a page action to an optional document companion, inject `Monica.UI.Hosting.UICompanionHost`. Show the action when `Available` is true and observe `Changed` while mounted. Recheck access and capture the intended record before dismissing an originating dialog. After its retirement, call `await companion.PrepareAsync(UIPageContext.For("ordering.orders", title, new { orderId }), question)`. This prepares editable input without submitting it. The page needs only the UI host.

Use scoped `UIDestinationNavigator` on the circuit dispatcher to list, resolve or open a destination. Cross-document navigation starts a new circuit. To register a document-wide component that survives route changes, use `options.AddOverlay<TComponent>(surface)`. Overlay libraries with Monica scoped CSS metadata contribute their styles to that surface.

## Protect unsaved changes

Render `<DraftNavigation />` in the interactive layout or only while an editor is open. Overlapping owners share one internal navigation handler. Set `data-mo-draft` on each stable region to its localized confirmation question. The first `input` marks that region dirty locally. For an edit controlled by a button, dispatch a bubbling `mo-draft-edit` event from the region. Replace the keyed region after save or discard. An unrelated navigation veto leaves protection in place.

When transport fails, `DocumentRecovery` sends `mo-draft-connection` with `event.detail` set to `offline` and then `restored` on reconnection. A dirty draft that prevents automatic replacement receives `expired`. Explicit circuit pauses use the Blazor handler. Editors must keep unconfirmed text selectable and block repeat submission until a matching receipt arrives or the operator reopens the editor to check the stored values. See `$monica-infra-jobs` → `references/scheduler-workbench.md#verify-policy-edits-after-a-disconnection`.

Keep `DocumentRecovery` available outside the interactive root, including in custom documents. Its controls remain usable during startup failure or loss of the circuit, including over an open modal. The reconnecting state displays the current attempt when available. The failed state offers a retry or a reload.

Recovery first tries to reconnect to the original circuit. If the circuit expired and a dirty region remains, the document preserves the current DOM and asks before a full reload. A [server snapshot](https://learn.microsoft.com/en-us/aspnet/core/blazor/state-management/server?view=aspnetcore-10.0#circuit-state-persistence) can only restore state the server received and persisted, such as fields marked with `[PersistentState]`. It cannot recover unsent text. Without a draft region the Host delegates to the [framework reconnection handler](https://raw.githubusercontent.com/dotnet/aspnetcore/v10.0.15/src/Components/Web.JS/src/Platform/Circuits/DefaultReconnectionHandler.ts). The guard stores no field values and never replays a command. Applications own durable drafts and must reconcile a write when its reply was lost.

## Register document styles

Package the isolated styles of each document with its Razor libraries. The Host build target records the bundle path for each participating page library, including custom package IDs and base paths. NuGet supplies it through `buildTransitive` to projects consuming Host. When referencing Monica source projects from another repository, [import the target in the consuming Web and Razor projects](troubleshooting/static-assets.md#verify-scoped-style-registration). The Web executable's isolated bundle belongs to its single document. In a mixed host, an entry-owned Product page assembly or default Product layout claims the bundle for Product. An entry-owned Console document or registered Console workbench claims it for Console. If neither claims it, set `options.EntryStyleSheetSurface` to `UISurface.Product` or `UISurface.Console`. If both claim it, move the styles into separate page libraries. A contradictory declaration fails at startup.

Register standalone component libraries and libraries built without that metadata explicitly, for example `options.AddStyleSheet(UISurface.Product, "_content/Acme.Parts/Acme.Parts.bundle.scp.css")`. Use the actual logical path. The SDK's aggregate `*.styles.css` also imports inactive workbenches, even with diagnostics switched off. Mixed hosts reject that aggregate.

## Start a custom document

A custom `AddUIHost<TRoot>()` includes the root assembly as product pages. In the head put `<ImportMap />` immediately after `<base href="@Navigation.BaseUri" />` and before any module script. For a strict Content Security Policy, supply the authorized nonce on the inline import map. Resolve module script sources with `@Assets[assetKey]`. Include `<DocumentStyles Surface="UISurface.Product" />`, interactive `HeadOutlet` and `AppRouter`, `<DocumentRecovery />` and the boot scripts below. The document components are in `Monica.UI.Hosting` and the router is in `Monica.UI.Routing`.

The interactive router owns navigation. A history move during startup must not start a competing fetch. In a custom root, place these scripts in the server-rendered body immediately after `<DocumentRecovery />`. Keep the second script parser-blocking. Its `data-mo-pending-start` marker lets the recovery module offer a reload if the startup script fails to load. If the application owns startup, omit the second script and call `Blazor.start` once at `DOMContentLoaded`, after the modules have registered. Await `MoHost.prepareModules()` before starting when the root includes `data-mo-module` scripts. Pass both [`ssr.disableDomPreservation`](https://learn.microsoft.com/en-us/aspnet/core/blazor/fundamentals/startup?view=aspnetcore-10.0#disable-enhanced-navigation-and-form-handling) set to `true` and `circuit.reconnectionHandler` set to `MoHost.reconnectionHandler`.

```razor
<script src="@Assets["_framework/blazor.web.js"]" autostart="false"></script>
<script data-mo-pending-start src="@Assets["_content/Monica.UI.Host/js/document-start.js"]"></script>
```
