# Diagnose UI route and refresh 404s

Use this reference when a Blazor page opens through in-app navigation but its URL returns 404 in a new tab or after refresh. A 404 for the startup script or a stylesheet belongs to [static assets](static-assets.md).

## Separate document routing from navigation

Capture the exact page URL, response status, redirects, and the process serving it. Check that the component declares the expected `@page` or `[Route]` template. Compare a direct request to that host with the externally served URL when a proxy or application path prefix is involved. For authentication redirects or denied access, follow [operational page access](../shell-and-access.md#operational-page-access-and-error-boundaries).

After `app.MapMonica()` check `IPageCatalog.IsComponentEnabled(typeof(YourPage))`. HTTP endpoint matching and interactive routing both depend on it. Inspect the document and route templates with `PageDiagnostics.ExplainPage(typeof(YourPage))`.

| Document | Registration to check |
| --- | --- |
| Product | Register the library through `AddUIHost(options => options.AddPageAssembly(...))`. Its routable components work without a menu entry. `TryGetRegisteredPage` returns `false` for Product pages. |
| Console | Check that the workbench module is enabled and [registers the component](../shell-and-access.md#contribute-module-navigation-and-routes), even for a hidden page. Look it up with `TryGetRegisteredPage` by type or exact Razor template, such as `/reports/{id:int}`. Supplying `/reports/42` cannot match that template. |

The shared `AppRouter` and server endpoints need the same page assemblies. Adding a library only to a custom router's `AdditionalAssemblies` can leave direct HTTP requests unmapped. Filtering the list by the current document can break programmatic navigation between surfaces.

After navigation guards allow a visit across surfaces, the document boundary reloads the destination. The destination document checks page access. If a fragment triggers repeated reloads, check for a custom `NavigateTo` on the current URI. Verify the Host navigation and recovery scripts and the base URI, including any proxy prefix.

## Check the serving host and custom root

Confirm that the actual Web host completes `AddMonica(...)`, `UseMonica()`, and `MapMonica()` on the same application. Monica rejects an incomplete or incorrectly ordered Web lifecycle at startup, so resolve any startup failure before diagnosing a running page. Check the listening process when an older host appears to keep serving content.

For `AddUIHost<TRoot>()`, the root assembly is included automatically; additional page libraries still belong in the host's page-assembly selection. The custom root owns its router and must use the same assembly set. Reuse `AppRouter` when its behavior fits. Keep a custom root's interactive rendering and providers aligned with the [hosting contract](../application-hosting.md).

If the direct host route works but the public URL fails, compare the proxy's forwarded path and application base path with the component route. Preserve real HTTP/API failures while repairing the specific routing boundary; a catch-all success page can hide the original 404 without mapping the component.

## Verify the repaired boundary

Open the page URL in a new tab, refresh it, and navigate to it from another page. Confirm the expected component renders in all three cases, then perform an interactive action. Repeat through the public path when deployment routing was involved.
