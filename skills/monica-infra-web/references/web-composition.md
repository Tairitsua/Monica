# Compose a Monica Web API

Choose the smallest package that supplies the endpoint:

| Need | Host registration inside `builder.AddMonica(...)` |
| --- | --- |
| MVC and generated receivers without EF Core or Repository | `Monica.WebApi`: `monica.AddWebApi()` includes Application, AutoControllers, ModelQuery, scoped service caching, Swagger, authorization, mediator and exception handling. |
| EF Core translation without repository-backed controllers | `Monica.WebApi.Crud`: `monica.AddModelQuery().UseEntityFrameworkCore()`; see [ModelQuery](model-query.md). |
| Repository-backed [typed CRUD](typed-crud.md) | `Monica.WebApi.Crud`: `monica.AddWebApiCrud()` plus the repository store. This includes EF translation. |
| Architecture discovery and optional operator pages | `Monica.BuildingBlocks` and `Monica.BuildingBlocks.UI` under `src/BuildingBlocks/`; see [Building Blocks](building-block-catalog.md). Neither discovery nor `AddWebApi()` enables CRUD. |

Select authentication, EventBus transports, permission handlers and CORS independently. The example opts into JWT. Configure [permission rules](access-control.md) for protected entry points, including Swagger.

## Compose one Web host

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;

var builder = WebApplication.CreateBuilder(args);
builder.AddMonica(monica =>
{
    monica.ConfigureTypeDiscovery(options =>
        options.Add("Domains.Ordering", "Platform.Protocol"));
    monica.AddWebApi();
    monica.AddAuthentication(options =>
    {
        options.Secret = builder.Configuration["Auth:Secret"]
            ?? throw new InvalidOperationException("Auth:Secret is required.");
        options.Issuer = "my-app";
        options.Audience = "my-app";
    });
    monica.AddEventBus().UseNoOpDistributedEventBus(); // Local example only.
    monica.AddBuildingBlocks();
});
var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
```

`AddAutoControllers()` registers discovered `ControllerBase` classes, including generated receivers, for transient activation. `AddWebApiCrud()` does the same for concrete `ICrudApplicationService` types. Both preserve earlier explicit registrations.

`AddBuildingBlocks()` adds architecture discovery independently of the transport. The no-op distributed transport above is for the local Web API example. Choose a real provider when events must cross processes. Include domain and protocol assemblies in type discovery so controllers, application services, and Building Blocks are present in the host catalog. The application owns the request contracts; [HTTP endpoints](endpoints-and-execution.md) explains how the host publishes and admits them.

The Web host calls `UseMonica()` then `MapMonica()` on the built app as shown; [host composition](../../monica-infra-hosting/references/host-composition.md) owns the graph lifecycle and generic-host rules.

The reference application's `examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api/Program.cs` demonstrates the bundle with explicit Building Blocks, EventBus, type discovery, and Swagger options. Bundle membership is in `src/Web/Monica.WebApi/Modules/ModuleWebApi.cs`; Building Blocks requirements are in `src/BuildingBlocks/Monica.BuildingBlocks/Modules/ModuleBuildingBlocks.cs`; Web lifecycle is in `src/Foundation/Monica.Core/Modularity/Extensions/MonicaApplicationBuilderExtensions.cs`.
