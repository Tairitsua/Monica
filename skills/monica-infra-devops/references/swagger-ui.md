# OpenAPI workbench

`AddSwagger()` publishes OpenAPI documents at `/swagger/{documentName}/swagger.json`. Grant `Swagger.View` for the documents, workbench and `/swagger/index.html` redirect in every environment. An unconfigured host denies access.

`AddSwaggerUI()` (package `Monica.WebApi.UI`) adds the controlled Interactive Server workbench at `/swagger` and `/swagger/{DocumentName}`. It composes OpenAPI, localization, Console hosting and Markdown presentation. The Shell is optional. For a .NET 10 web executable without local Razor files, enable `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>` in the executable project. See [API documentation and visibility](../../monica-infra-web/references/api-documentation-and-visibility.md) for document assignment.

## Register and control access

```csharp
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
- `AddUIShell()` enables shared navigation. `SwaggerUiChromeMode.Standalone` starts focused by default. Choose `SwaggerUiChromeMode.Shell` to show navigation initially.
- `AddToNavigation = false` hides the menu entry while keeping both routes available. `SetAsRootRoute()` opts in to a root redirect to `/swagger`. The `/swagger/index.html` redirect preserves the query and mounted PathBase.
- `UseAuth` describes the operation credential scheme. See `$monica-infra-web` → `references/access-control.md` for admission.
- Enabled buttons sort by `Order`. Local paths retain PathBase; absolute HTTP(S) links are supported.

## Browse documents and send requests

With multiple documents, `/swagger` prerenders the overview and starts indexing the selected document. Once connected, the circuit requests the rest with bounded concurrency. Open ready rows immediately. Row timings exclude queue time. The host shares work and snapshots across sessions until refresh. Retry failed documents individually.

A single document opens directly. Use `/swagger/{DocumentName}` to load just one on a cold host. Search by path, title or schema reference. All-document search loads missing documents. Operation and schema selections support deep links and reference inspectors.

Send explicit browser requests with documented parameters and JSON, text, URL-encoded, multipart or binary bodies. Files stay in the browser. Cookie parameters are documentation only. Synthetic SignalR operations carrying `x-monica-documentation-only` render method contracts without HTTP execution. Requests are limited to the current origin or documented servers and subject to CORS and API authorization. Circuit drafts mark prior responses stale on edits; large/binary responses remain browser-downloadable. `MaxInlineResponseBytes` defaults to 1,572,864: larger text responses show an inline UTF-8 preview capped at the smaller of this limit and 64 KiB, with the complete response available for download.

Bearer, Basic and header/query API keys are supported. OAuth2 and OpenID Connect flows are documented only. Credentials stay in circuit memory by default. `PersistAuthorization` opts into tab-scoped session storage. Check the selected documents before applying or clearing credentials. Displayed JWT claims are unverified.
