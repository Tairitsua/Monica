# Standalone Swagger workbench

`AddSwaggerUI()` (package `Monica.WebApi.UI`) composes Monica's first-party OpenAPI generation and localization, enhancing the native offline Monica OpenAPI 3.0 Explorer with Monica themes and optional navigation links without requiring the Blazor shell. Document assignment and endpoint visibility belong to [API documentation and visibility](../../monica-infra-web/references/api-documentation-and-visibility.md).

The Explorer is designed for Monica-produced OpenAPI 3.0 documents. Browse operation and schema descriptions, execute ordinary HTTP endpoints with JSON, URL-encoded form, multipart file, text or binary request bodies, and use JWT Bearer, Basic or header/query API Key authorization. Cookie parameters are read-only documentation. Synthetic SignalR operations marked `x-monica-documentation-only` show the contract and its schemas without an HTTP Execute button. OAuth2 flows and raw JavaScript request/response interceptors are not supported. Authorization is in memory by default; `SwaggerUiOptions.PersistAuthorization` opts into origin-scoped session storage.

## Register and customize navigation

```csharp
using Monica.Modules;
using Monica.UI.Theming;

builder.Services.AddEndpointsApiExplorer();
builder.AddMonica(monica =>
{
    monica.AddSwagger(options =>
    {
        options.BusinessDocumentTitle = "Ordering API";
        options.RoutePrefix = "docs/api";
    });
    monica.AddSwaggerUI()
        .AddNavigationButton("System information", "~/system-info", "Inspect this host", order: 10);
    monica.AddUIShell(options => options.DefaultTheme = MonicaThemeKind.Grove);
    monica.AddSystemInfoUI();
});
app.UseMonica();
app.MapMonica();
```

- **API Explorer & static assets:** include `AddEndpointsApiExplorer()` for Minimal APIs. The Explorer's core assets are embedded; the optional theme and localization presentation assets are Razor class library assets. `app.MapMonica()` maps them when the UI host is composed; standalone hosts without that module must call `app.MapStaticAssets()` explicitly. Verify the theme CSS, script and shared fonts under the actual PathBase, not just the HTML.
- **Navigation buttons:** `NavigationButtons` defaults to empty, ordered by `Order` (default `0`). Root-relative paths (`~/` or `/`) resolve automatically within `PathBase` (do not prepend PathBase manually). Links are navigation only, not authorization.
- **Root redirect caveat:** `SetAsRootRoute()` redirects `/` to `/swagger` and assumes the default prefix; with a custom or empty `RoutePrefix`, configure the root redirect explicitly.

## Theming and access boundary

- Shares the `mo:theme:data` browser preference with the Blazor shell (`$monica-infra-ui`, `references/theme-and-localization.md`), defaulting to `MonicaThemeKind.Default` light mode when no shell is configured.
- `UseAuth` configures OpenAPI Bearer metadata only—it does **not** restrict HTTP access to the Swagger UI or JSON documents. Enforce authentication/authorization separately on the host.
