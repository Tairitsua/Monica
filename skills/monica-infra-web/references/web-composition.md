# Compose a Monica Web API

The Web layer turns a composed module graph into middleware and endpoints. `AddWebApi()` bundles Application, MVC/AutoControllers, ModelQuery, conventional DI, Swagger, JWT authentication, mediator, and exception handling. For repository-backed controllers, reference `Monica.WebApi.Crud`, call `AddWebApiCrud()` and configure the repository store. Neither `AddWebApi()` nor `AddBuildingBlocks()` enables CRUD. Select Building Blocks, EventBus transports, permission-bit authorization, and CORS as needed. [ModelQuery](model-query.md) can also be registered independently for model metadata, filtering, fuzzy matching, and field projection.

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

`AddBuildingBlocks()` adds architecture discovery independently of the transport. The no-op distributed transport above is for the local Web API example. Choose a real provider when events must cross processes. Include domain and protocol assemblies in type discovery so controllers, application services, and Building Blocks are present in the host catalog. The application owns the request contracts; [HTTP endpoints](endpoints-and-execution.md) explains how the host publishes and admits them.

The Web host calls `UseMonica()` then `MapMonica()` on the built app as shown; [host composition](../../monica-infra-hosting/references/host-composition.md) owns the graph lifecycle and generic-host rules.

The reference application's `examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api/Program.cs` demonstrates the bundle with explicit Building Blocks, EventBus, type discovery, and Swagger options. Bundle membership is in `src/Web/Monica.WebApi/Modules/ModuleWebApi.cs`; Building Blocks requirements are in `src/BuildingBlocks/Monica.BuildingBlocks/Modules/ModuleBuildingBlocks.cs`; Web lifecycle is in `src/Foundation/Monica.Core/Modularity/Extensions/MonicaApplicationBuilderExtensions.cs`.
