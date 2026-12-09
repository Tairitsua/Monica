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
using Monica.SignalR.Annotations;

namespace Test.Monica.SignalR.Modules;

public abstract class RealtimeHubBase : Hub
{
    public string InheritedEcho(string value) => value;
    public override Task OnConnectedAsync() => base.OnConnectedAsync();
}

[SignalRHub("/hubs/realtime", autoDiscoverMethods: true, description: "Realtime operations", hubMethodsScan: SignalRHubMethodsScan.IncludeInherited)]
public sealed class RealtimeHub : RealtimeHubBase
{
    public string Echo(string value) => value;

    [SignalRMethod(name: "Update", summary: "Update plan", description: "Updates a realtime plan.")]
    public ValueTask<RealtimeResult> UpdatePlan(RealtimePlan plan, bool isNew, RealtimeFilter filter, int version,
        CancellationToken cancellationToken, [SignalRHidden] HiddenParameter secret, string? note = null) =>
        ValueTask.FromResult(new RealtimeResult(version));

    [SignalRHidden]
    public HiddenMethodPayload Ignore(HiddenMethodPayload payload) => payload;
}

public sealed record RealtimePlan(string Name, RealtimePlanDetail? Detail = null);
public sealed record RealtimePlanDetail(long Id);
public sealed record RealtimeFilter(int Count);
public sealed record RealtimeResult(int Version);
public sealed record HiddenParameter(string Secret);
public sealed record HiddenMethodPayload(string Secret);
public sealed record HostExcludedPayload(string Value);
public sealed record UnmarkedPayload(string Value);

[SignalRHub("/hubs/explicit", autoDiscoverMethods: true, documentNames: new[] { "explicit" })]
public sealed class ExplicitHub : Hub
{
    public string Echo(string value) => value;
    public HostExcludedPayload Hidden(HostExcludedPayload value) => value;
}

[SignalRHub("/hubs/grouped", autoDiscoverMethods: true, tag: "grouped")]
public sealed class GroupedHub : Hub
{
    public string Echo(string value) => value;
}

[SignalRHub("/hubs/all", autoDiscoverMethods: true, documentNames: new string[0])]
public sealed class AllDocumentsHub : Hub
{
    public string Echo(string value) => value;
}

public interface IBaseContract { Task Notify(string value); }
public interface IFirstContract : IBaseContract;
public interface ISecondContract : IBaseContract;

[SignalRHub("/contract", autoDiscoverMethods: true, documentNames: new[] { "explicit" }, hubMethodsScan: SignalRHubMethodsScan.IncludeInherited)]
public interface IDocumentedContract : IFirstContract, ISecondContract;

[SignalRHub]
public sealed class AnnotatedOnlyHub : RealtimeHubBase
{
    [SignalRMethod]
    public Task<RealtimeResult> Marked(int version, string? name) => Task.FromResult(new RealtimeResult(version));

    [SignalRMethod]
    public IAsyncEnumerable<int> Stream(string name) => throw new NotSupportedException();

    [SignalRMethod]
    public ValueTask NoBody() => ValueTask.CompletedTask;

    public UnmarkedPayload Unmarked(UnmarkedPayload payload) => payload;
}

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
