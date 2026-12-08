# Standalone Swagger workbench

`AddSwaggerUI()` (package `Monica.WebApi.UI`) composes Monica's Swagger generation and localization, enhancing the standalone Swagger index with Monica themes and optional navigation links without requiring the Blazor shell. Document assignment and endpoint visibility belong to [API documentation and visibility](../../monica-infra-web/references/api-documentation-and-visibility.md).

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

- **API Explorer & static assets:** include `AddEndpointsApiExplorer()` for Minimal APIs and map RCL static assets (`app.MapMonica()` or `app.MapStaticAssets()`). An HTTP 200 on the Swagger HTML does not verify that Monica CSS/JS/font assets loaded under a non-root PathBase.
- **Navigation buttons:** `NavigationButtons` defaults to empty, ordered by `Order` (default `0`). Root-relative paths (`~/` or `/`) resolve automatically within `PathBase` (do not prepend PathBase manually). Links are navigation only, not authorization.
- **Root redirect caveat:** `SetAsRootRoute()` redirects `/` to `/swagger` and assumes the default prefix; with a custom or empty `RoutePrefix`, configure the root redirect explicitly.

## Theming and access boundary

- Shares the `mo:theme:data` browser preference with the Blazor shell (`$monica-infra-ui`, `references/theme-and-localization.md`), defaulting to `MonicaThemeKind.Default` light mode when no shell is configured.
- `UseAuth` configures OpenAPI Bearer metadata only—it does **not** restrict HTTP access to the Swagger UI or JSON documents. Enforce authentication/authorization separately on the host.
