using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Identity;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.Modules;
using Monica.Testing.Hosting;

namespace Test.Monica.DataChannel.Support;

internal sealed class DataChannelTestApplicationFactory(DataChannelScenario scenario, int historyCapacity = 3,
    bool managementApi = false, bool inspectOnly = false, ICircuitPrincipalAccessor? circuit = null) : MonicaTestApplicationFactory<DataChannelTestApplicationFactory>
{
    protected override Func<Type, bool> FilterDiscoveredType =>
        TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        builder.AddAuthorization(auth =>
        {
            if (inspectOnly) auth.For(DataChannelPermissions.View).AllowAnonymous();
            else auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous();
        });
        builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
        if (historyCapacity > 0) builder.AddExceptionMonitor(options => options.MaxRetainedPerInstance = historyCapacity);
        var channel = builder.AddDataChannel(options =>
        {
            options.InitThreadCount = 1;
        }).UseSetup<DataChannelScenarioSetup>();
        if (managementApi) channel.UseManagementApi();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton(scenario);
        if (circuit is not null) services.AddSingleton(circuit);
    }
}

internal sealed class DataChannelScenario
{
    public List<ScenarioChannel> Channels { get; } = [new()];
    public ScenarioChannel Primary => Channels[0];
    public ScenarioChannel Find(string id) => Channels.Single(channel => channel.Id == id);
}

internal sealed class ScenarioChannel
{
    public string Id { get; init; } = "orders:α/outer";
    public string? GroupId { get; init; } = "operations/東京";
    public EndpointBehavior Inner { get; } = new();
    public EndpointBehavior Outer { get; } = new();
    public List<Middleware> ToLocal { get; } = [];
    public List<Middleware> ToPeer { get; } = [];
}

internal sealed class EndpointBehavior
{
    private int _initializationCalls;
    public int InitializationCalls => Volatile.Read(ref _initializationCalls);
    public Func<CancellationToken, Task> Initialization { get; set; } = _ => Task.CompletedTask;
    public bool FailReceive { get; set; }
    public ConcurrentQueue<string> Receipts { get; } = new();

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _initializationCalls);
        return Initialization(cancellationToken);
    }

    public Task ReceiveAsync(string message)
    {
        if (FailReceive) throw new InvalidOperationException($"Local receive failed for '{message}'.");
        Receipts.Enqueue(message);
        return Task.CompletedTask;
    }
}

internal sealed class DataChannelScenarioSetup(DataChannelScenario scenario) : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar registrar)
    {
        foreach (var channel in scenario.Channels)
            registrar.Add(new ChannelOptions
            {
                Id = channel.Id, GroupId = channel.GroupId, Flow = ChannelFlow.Duplex,
                Local = new ApplicationEndpoint<ScenarioReceiver, string>(),
                Peer = new ScenarioTransport(channel.Outer),
                ToLocalMiddleware = channel.ToLocal, ToPeerMiddleware = channel.ToPeer
            });
    }
}

internal sealed class ScenarioReceiver(DataChannelScenario scenario) : IChannelReceiver<string>
{
    public ValueTask ReceiveAsync(string message, ChannelContext context, CancellationToken token) =>
        new(scenario.Find(context.ChannelId).Inner.ReceiveAsync(message));
}

internal sealed class ScenarioTransport(EndpointBehavior behavior) : TransportOptions<ScenarioPeerEndpoint, string, string>
{
    public EndpointBehavior Behavior { get; } = behavior;
}

internal sealed class ScenarioPeerEndpoint(ScenarioTransport options) : CommunicationEndpointBase<string, string>
{
    public override Task InitAsync(CancellationToken token = default) => options.Behavior.InitializeAsync(token);
    public Task InjectAsync(string message, CancellationToken token) => DeliverMessageAsync(message, token);
    protected override Task WriteAsync(string message, ChannelWriteContext context) => options.Behavior.ReceiveAsync(message);
}

internal static class TestChannels
{
    public static ChannelOptions Loopback(string id) => new()
    {
        Id = id, Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<string>(),
        Peer = new ApplicationEndpoint<Sink>()
    };

    private sealed class Sink : IChannelReceiver<string>
    {
        public ValueTask ReceiveAsync(string message, ChannelContext context, CancellationToken token) => default;
    }
}
