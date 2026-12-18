# Compose a Monica Web API

| Need | Host registration in `builder.AddMonica(...)` |
| --- | --- |
| Receive application operations over HTTP | `monica.AddApplicationEndpoints()` from `Monica.WebApi`, with an application manifest and deployment |
| Standard application HTTP and OpenAPI bundle | `monica.AddWebApi()` adds application execution, endpoints and Swagger. Select [DI diagnostics](../../monica-infra-hosting/references/dependency-injection.md#diagnostics-and-workbench) separately. |
| Model metadata HTTP endpoint | `monica.AddModelQuery().UseStatusEndpoint()` with the relevant ModelQuery providers |
| Repository-backed resource operations | Use [resource operations](resource-operations.md) and register the EF Core query executor and store |
| Architecture catalog and optional workbench | Register `Monica.BuildingBlocks` and its optional UI separately |

A host with typed application callers selects `AddApplicationInvocation()`. Configure an HTTP destination provider for calls requiring another AppId. Configure authentication, permission rules, CORS, and EventBus transport according to the host's needs.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.ConfigureTypeDiscovery(options =>
        options.Add("Domains.Ordering", "Roles.Ordering", "Platform.Protocol"));
    monica.AddApplicationInvocation();
    monica.AddWebApi();
});
var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

The executable references its local roles and declares `[assembly: ApplicationHost]`. Set the AppId and role placement through the [application model](../../monica-infra-hosting/references/application-model.md). `AddApplicationEndpoints()` maps the local execution bindings for published operations. The [HTTP endpoint contract](endpoints-and-execution.md) describes exposure and admission.

Grant [permission rules](access-control.md) for protected operations and Swagger. See [host composition](../../monica-infra-hosting/references/host-composition.md) for the web and generic-host lifecycle.
