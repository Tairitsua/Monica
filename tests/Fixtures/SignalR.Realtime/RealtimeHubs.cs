using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Metrics;
using SignalRSwaggerGen;
using SignalRSwaggerGen.Attributes;
using SignalRSwaggerGen.Enums;

namespace Test.Monica.SignalR.Modules;

[SignalRHub("/hubs/realtime", autoDiscover: AutoDiscover.MethodsAndParams, hubMethodsScan: HubMethodsScan.IncludeInherited)]
public sealed class RealtimeHub : Hub
{
    public string Echo(string value) => value;
}

[SignalRHub("/hubs/explicit", autoDiscover: AutoDiscover.MethodsAndParams, documentNames: new[] { "explicit" })]
public sealed class ExplicitHub : Hub
{
    public string Echo(string value) => value;
    public string Hidden(string value) => value;
}

[SignalRHub("/hubs/grouped", autoDiscover: AutoDiscover.MethodsAndParams, tag: "grouped")]
public sealed class GroupedHub : Hub
{
    public string Echo(string value) => value;
}

[SignalRHub("/hubs/all", autoDiscover: AutoDiscover.MethodsAndParams, documentNames: new string[0])]
public sealed class AllDocumentsHub : Hub
{
    public string Echo(string value) => value;
}

public interface IBaseContract { Task Notify(string value); }

[SignalRHub("/contract", autoDiscover: AutoDiscover.MethodsAndParams, documentNames: new[] { "explicit" }, hubMethodsScan: HubMethodsScan.IncludeInherited)]
public interface IDocumentedContract : IBaseContract;

internal interface IClient : ISignalRHubContract;

internal sealed class OperatorHub(ISignalRConnectionRegistry registry, ILogger<OperatorHub> logger)
    : SignalRHub<IClient>(registry, logger);

internal sealed class TestHubOperator(IHubContext<OperatorHub, IClient> context,
    ISignalRConnectionRegistry registry, SignalRSendMetrics metrics)
    : CurrentUserSignalRHubOperator<IClient, OperatorHub>(context, registry, metrics);

internal sealed class HttpEndpointModule : MonicaModule<HttpEndpointOptions>, IWebHostRequiredModule
{
    public override void ConfigureEndpoints(WebModuleContext<HttpEndpointOptions> context)
        => context.ApplicationBuilder.UseEndpoints(endpoints => endpoints.MapGet("/swagger-test/http", () => "http"));
}

internal sealed class HttpEndpointOptions : ModuleOptions<HttpEndpointModule>;
