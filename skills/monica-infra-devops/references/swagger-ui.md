# OpenAPI workbench

Grant `Swagger.View` for both the workbench and the underlying OpenAPI documents. The `/swagger/index.html` redirect checks the same permission. An unconfigured host denies access.

`AddSwaggerUI()` (package `Monica.WebApi.UI`) adds the controlled Interactive Server workbench at `/swagger` and `/swagger/{DocumentName}`. It composes OpenAPI, localization, Console hosting and Markdown presentation. The Shell is optional. Enable `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>` in the executable project, even for API-only hosts. See [API documentation and visibility](../../monica-infra-web/references/api-documentation-and-visibility.md) for document assignment.

## Register and control access

```csharp
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddAuthorization(options =>
    options.AddPolicy("OperationsViewer", policy => policy.RequireAuthenticatedUser()));
builder.AddMonica(monica =>
{
    monica.AddSwagger(options => options.BusinessDocumentTitle = "Ordering API");
    monica.AddAuthorization(a => a.For(SwaggerPermissions.View).RequirePolicy("OperationsViewer"));
    monica.AddSwaggerUI(options =>
    {
        options.ChromeMode = SwaggerUiChromeMode.Standalone;
    }).AddNavigationButton("Product", "~/product");
});
var app = builder.Build();
// Configure the host's authentication middleware and scheme.
app.UseMonica();
app.MapMonica();
```

- With no Shell, the workbench owns its search, theme, culture and toolbar. Add a local navigation button for an explicit return path.
- Call `monica.AddUIShell()` to enable shared navigation and home resolution. In this composition the default `Standalone` mode starts focused. Choose `SwaggerUiChromeMode.Shell` to show navigation initially. Alt+Shift+F changes focus in the same circuit and keeps request drafts. Ctrl/Cmd+K opens the workbench palette in focus mode or the configured Shell search when visible. Both searches list authorized navigation destinations. Aliases of the same page share one access check per search snapshot.
- `UISwaggerPage` owns both routes. Its only concrete route, `/swagger`, is the default destination. `AddToNavigation` defaults to true. Turn it off to hide the Documentation entry while keeping both routes available to authorized callers. `SetAsRootRoute()` opts in to a root redirect to `/swagger`. `/swagger/index.html` redirects to the page, preserving query and mounted PathBase.
- Both page routes and `/swagger/{documentName}/swagger.json` require `Swagger.View` in every environment. `UseAuth` describes the operation credential scheme. See $monica-infra-web (`references/access-control.md`) for admission.
- Enabled buttons sort by `Order`. Local paths retain PathBase; absolute HTTP(S) links are supported.

## Browse documents and send requests

With multiple documents, `/swagger` prerenders the overview and starts indexing the selected document. Once connected, the circuit requests the rest with bounded concurrency. Open ready rows immediately. Row timings exclude queue time. The host shares work and snapshots across sessions until refresh. Retry failed documents individually.

A single document opens directly. Use `/swagger/{DocumentName}` to load just one on a cold host. Search by path, title or schema reference. All-document search loads missing documents. Operation and schema selections support deep links and reference inspectors.

Send explicit browser requests with documented parameters and JSON, text, URL-encoded, multipart or binary bodies. Files stay in the browser. Cookie parameters are documentation only. Synthetic SignalR operations carrying `x-monica-documentation-only` render method contracts without HTTP execution. Requests are limited to the current origin or documented servers and subject to CORS and API authorization. Circuit drafts mark prior responses stale on edits; large/binary responses remain browser-downloadable. `MaxInlineResponseBytes` defaults to 1,572,864: larger text responses show an inline UTF-8 preview capped at the smaller of this limit and 64 KiB, with the complete response available for download.

Bearer, Basic and header/query API keys are supported; OAuth2 and OpenID Connect flows are documented but not initiated. `PersistAuthorization` defaults to false (circuit memory). Explicit opt-in saves document credentials to tab-scoped session storage. Check the scope and selected documents before applying or clearing. A delayed action for a different scope, document set or refreshed document is ignored. Use the updated sheet to submit. Each submission updates the matching schemes together and persists each affected document once when enabled. JWT claims are unverified local display information. The workbench never grants access by decoding a token.

## Breaking changes

`AddSwagger()` is now headless. The embedded vanilla Explorer, UI middleware, `RoutePrefix`, `ExtendSwaggerUIAction`, `SwaggerUiOptions` and `ISwaggerUIOptionsEnhancer` are removed. Register `AddSwaggerUI()` for a user interface and configure its own options; generated documents and their HTTP namespace are unchanged.
