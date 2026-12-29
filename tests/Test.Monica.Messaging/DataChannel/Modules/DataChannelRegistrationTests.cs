using Monica.Core.ObservableInstance.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.ApplicationRoles;
using Monica.Core.Modularity.Abstractions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.DataChannel.Modules;

public sealed class DataChannelRegistrationTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 3)]
    public async Task CompositionFailure_AbortsStartupAndReleasesMaterializedEndpoints(bool failDeclaration, int expectedDisposals)
    {
        var scenario = new Scenario { FailDeclaration = failDeclaration, FailMaterialization = !failDeclaration };
        var token = TestContext.Current.CancellationToken;
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => new Factory(scenario).CreateAsync(cancellationToken: token));
        Assert.Contains("private-detail", failure.ToString());
        Assert.Equal(expectedDisposals, scenario.Disposals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shutdown_CancelsHeldDeliveryRegardlessOfRolePlacement(bool placed)
    {
        var token = TestContext.Current.CancellationToken;
        var scenario = new Scenario { Placed = placed };
        await using var host = await new Factory(scenario).CreateAsync(cancellationToken: token);
        var channel = host.Services.GetRequiredService<IDataChannelManager>().Fetch("first")!;
        var resource = Assert.Single(host.Services.GetServices<IRuntimeResourceSource>().SelectMany(s => s.GetResources()),
            row => row.Kind == "DataChannel" && row.InstanceId == channel.Id);
        Assert.Equal(channel.Pipe.InstanceId, resource.RegistrationId);
        Assert.Equal(typeof(FirstSetup), resource.ResourceType);
        Assert.Equal(placed ? "selected" : null, resource.RoleId);
        var delivery = host.Services.GetRequiredService<IDataChannelManager>().GetWriter<string>(channel.Id).WriteAsync("held", token).AsTask();
        await scenario.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        var monitor = host.Services.GetRequiredService<IExceptionMonitor>();
        var stopping = host.DisposeAsync().AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery.WaitAsync(TimeSpan.FromSeconds(5), token));
        await stopping.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(0, monitor.Read(channel.Id, channel.Pipe.InstanceId).Total);
    }

    private sealed class Factory(Scenario scenario) : MonicaTestApplicationFactory<DataChannelRegistrationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddExceptionMonitor();
            builder.AddDataChannel().UseSetup<FirstSetup>().UseSetup<SecondSetup>();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton(scenario);
            services.AddSingleton<IRolePlacement>(scenario);
        }
    }

    private sealed class Scenario : IRolePlacement
    {
        public bool FailDeclaration { get; init; }
        public bool FailMaterialization { get; init; }
        public bool Placed { get; init; }
        public int Disposals;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsRoleActive(string roleId) => true;
        public string? GetRoleId(Type implementationType, Type? registrationOwner = null) => Placed ? "selected" : null;
        public IReadOnlyList<string> GetAssignedRoles(IReadOnlyList<string> requiredByRoles) => requiredByRoles;
    }

    private sealed class FirstSetup : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar channels) =>
            channels.Add(Declaration("first"));
    }

    private sealed class SecondSetup(Scenario scenario) : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar channels)
        {
            if (scenario.FailDeclaration) throw new InvalidOperationException("private-detail");
            if (!scenario.FailMaterialization) return;
            channels.Add(Declaration("partial"));
            channels.Add(new ChannelOptions
            {
                Id = "broken", Local = new CountingOptions(), Peer = new BrokenOptions(), Flow = ChannelFlow.Duplex
            });
        }
    }

    private static ChannelOptions Declaration(string id) => new()
    {
        Id = id, Flow = ChannelFlow.LocalToPeer, DrainTimeout = TimeSpan.FromMilliseconds(250), Local = new WriterEndpoint<string>(), Peer = new CountingOptions()
    };

    private sealed class CountingOptions : TransportOptions<CountingEndpoint, string, string>;
    private sealed class BrokenOptions : TransportOptions<BrokenEndpoint, string, string>;

    private sealed class CountingEndpoint : CommunicationEndpointBase<string, string>
    {
        private readonly Scenario scenario;
        public CountingEndpoint(CountingOptions _, Scenario scenario) => this.scenario = scenario;

        public override Task DisposeAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref scenario.Disposals);
            return Task.CompletedTask;
        }

        protected override Task WriteAsync(string message, ChannelWriteContext data)
        {
            scenario.Entered.TrySetResult();
            return scenario.Release.Task.WaitAsync(data.CancellationToken);
        }
    }

    private sealed class BrokenEndpoint : CommunicationEndpointBase<string, string>
    {
        public BrokenEndpoint(BrokenOptions _) => throw new InvalidOperationException("private-detail");
    }
}
