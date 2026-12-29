using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Results;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.DataChannel;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Models;
using Monica.DataChannel.Providers.TCP;
using Monica.DataChannel.Providers.TCP.Utils;
using Monica.DataChannel.Services;
using Monica.Core.HostedService.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.DataChannel.Modules;

public sealed class DataChannelLifecycleTests
{
    [Fact]
    public async Task StartSetup_WhenManual_ShouldOnlyConstructSelectedSetupAndKeepOtherWorkHeld()
    {
        var probe = new Probe();
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var manager = app.Services.GetRequiredService<IDataChannelManager>();
        Assert.Empty(manager.FetchAll());
        Assert.Empty(probe.Constructed);
        Assert.All(lifecycle.GetSetups(), setup => Assert.Equal(DataChannelSetupState.Held, setup.State));
        var first = Setup<FirstSetup>(lifecycle);

        await lifecycle.StartSetupAsync(first.Id, TestContext.Current.CancellationToken);

        Assert.Equal([nameof(FirstSetup)], probe.Constructed);
        Assert.Equal(1, probe.SetupCalls);
        Assert.Equal(DataChannelSetupState.Running, Setup<FirstSetup>(lifecycle).State);
        Assert.Equal(DataChannelSetupState.Held, Setup<SecondSetup>(lifecycle).State);
        Assert.Equal(ActivationMode.Manual, Setup<FirstSetup>(lifecycle).Mode);
        Assert.Single(manager.FetchAll());
        Assert.True(probe.Open.ContainsKey("first"));
        Assert.Contains(app.Services.GetRequiredService<MonicaApplication>().ActivationResources,
            resource => resource.ImplementationType == typeof(ForbiddenWorker) && resource.Mode == ActivationMode.Manual);

        await lifecycle.StopSetupAsync(first.Id, TestContext.Current.CancellationToken);
        Assert.Empty(probe.Open);
        Assert.Equal(DataChannelSetupState.Stopped, Setup<FirstSetup>(lifecycle).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.GetWriter<string>("first").WriteAsync("held", TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.Fetch("first")!.ReInitialize(TestContext.Current.CancellationToken));
        await lifecycle.RestartSetupAsync(first.Id, TestContext.Current.CancellationToken);
        Assert.Equal(1, probe.SetupCalls);
        Assert.True(manager.Fetch("first")!.Pipe.IsInitialized);
        Assert.Equal(DataChannelSetupState.Held, Setup<SecondSetup>(lifecycle).State);
    }

    [Fact]
    public async Task StartSetup_WhenOneChannelFails_KeepsPeersAndRetriesOnlyMissingChannels()
    {
        var probe = new Probe { AddFailingChannel = true, Fail = true, AddTail = true };
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: token);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var manager = app.Services.GetRequiredService<IDataChannelManager>();
        var setup = Setup<FirstSetup>(lifecycle);
        using var scope = app.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<DataChannelFacade>().StartSetupAsync(setup.Id, token);
        Assert.False(result.IsSuccess());
        Assert.Contains("2 of 3", result.Message);
        Assert.Equal(["first", "tail"], probe.Open.Keys.Order());
        Assert.Equal(DataChannelSetupState.PartiallyRunning, Setup<FirstSetup>(lifecycle).State);
        Assert.Contains("failure", Setup<FirstSetup>(lifecycle).Error);
        Assert.Contains("Channel initialization failed", manager.Fetch("failure")!.Pipe.CaptureInitializationState().Error);
        manager.Fetch("first")!.Pipe.IsNotAvailable = true;
        probe.Fail = false;
        await lifecycle.StartSetupAsync(setup.Id, token);
        Assert.Equal(3, probe.Open.Count);
        Assert.Equal(1, probe.SetupCalls);
        Assert.Equal(1, probe.Starts["first"]);
        Assert.Equal(1, probe.Starts["tail"]);
        Assert.Equal(2, probe.Starts["failure"]);
        Assert.True(manager.Fetch("first")!.Pipe.IsNotAvailable);
        Assert.Null(Setup<FirstSetup>(lifecycle).Error);
        Assert.Equal(DataChannelSetupState.Running, Setup<FirstSetup>(lifecycle).State);
    }

    [Fact]
    public async Task AutomaticStartup_WhenAllFail_ReportsDegradationUntilLastChannelRecovers()
    {
        var probe = new Probe { AddFailingChannel = true, Fail = true, FailFirst = true };
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory(probe, automatic: true).CreateAsync(cancellationToken: token);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var manager = app.Services.GetRequiredService<IDataChannelManager>();
        var service = app.Services.GetServices<IHostedService>().OfType<DataChannelInitializerService>().Single();
        Assert.Equal(DataChannelSetupState.Failed, Setup<FirstSetup>(lifecycle).State);
        Assert.Equal(DataChannelSetupState.Running, Setup<SecondSetup>(lifecycle).State);
        Assert.Equal(HostedServiceState.Degraded, service.RuntimeInfo.CurrentState);
        probe.FailFirst = false;
        await manager.Fetch("first")!.ReInitialize(token);
        Assert.Equal(DataChannelSetupState.PartiallyRunning, Setup<FirstSetup>(lifecycle).State);
        Assert.Contains("failure", Setup<FirstSetup>(lifecycle).Error);
        Assert.Equal(HostedServiceState.Degraded, service.RuntimeInfo.CurrentState);
        probe.Fail = false;
        await manager.Fetch("failure")!.ReInitialize(token);
        Assert.Equal(DataChannelSetupState.Running, Setup<FirstSetup>(lifecycle).State);
        Assert.Equal(HostedServiceState.Running, service.RuntimeInfo.CurrentState);
        Assert.Null(Setup<FirstSetup>(lifecycle).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledRetry_LeavesPreviouslyInitializedPeersRunning(bool singleChannel)
    {
        var probe = new Probe { AddFailingChannel = true, Fail = true, AddTail = true, FailTail = true };
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: token);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var manager = app.Services.GetRequiredService<IDataChannelManager>();
        var setup = Setup<FirstSetup>(lifecycle);
        var error = await Assert.ThrowsAnyAsync<AggregateException>(() => lifecycle.StartSetupAsync(setup.Id, token));
        Assert.Equal(2, error.InnerExceptions.Count);
        probe.Fail = false;
        probe.BlockTail = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var start = singleChannel ? manager.Fetch("tail")!.ReInitialize(cancellation.Token)
            : lifecycle.StartSetupAsync(setup.Id, cancellation.Token);
        try
        {
            await probe.TailBlocked.Task.WaitAsync(token);
            Assert.True(manager.Fetch("tail")!.Pipe.IsInitializing);
            Assert.Equal(DataChannelSetupState.PartiallyRunning, Setup<FirstSetup>(lifecycle).State);
            Assert.Equal(!singleChannel, manager.Fetch("failure")!.Pipe.IsInitialized);
        }
        finally { await cancellation.CancelAsync(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(["first"], probe.Open.Keys);
        Assert.Equal(DataChannelSetupState.PartiallyRunning, Setup<FirstSetup>(lifecycle).State);
        await lifecycle.StopSetupAsync(setup.Id, token);
        Assert.Empty(probe.Open);
        probe.BlockTail = probe.FailTail = false;
        await lifecycle.RestartSetupAsync(setup.Id, token);
        Assert.Equal(3, probe.Open.Count);
    }

    [Fact]
    public async Task StartSetup_WhenCancelled_ShouldDrainCleanupAndRejectConcurrentCommands()
    {
        var probe = new Probe { BlockInitialization = true };
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var setup = Setup<FirstSetup>(lifecycle);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var start = lifecycle.StartSetupAsync(setup.Id, cancellation.Token);
        try
        {
            await probe.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(DataChannelSetupState.Starting, Setup<FirstSetup>(lifecycle).State);
            await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartSetupAsync(setup.Id, TestContext.Current.CancellationToken));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
            Assert.Empty(probe.Open);
            Assert.All(probe.CleanupTokens, token => Assert.False(token.CanBeCanceled));
            probe.BlockInitialization = false;
            await lifecycle.StartSetupAsync(setup.Id, TestContext.Current.CancellationToken);
            Assert.Equal(DataChannelSetupState.Running, Setup<FirstSetup>(lifecycle).State);
        }
        finally { cancellation.Cancel(); try { await start; } catch (OperationCanceledException) { } }
    }

    [Fact]
    public async Task StartSetup_WhenOwnerDisabled_ShouldRejectBeforeConstruction()
    {
        var probe = new Probe();
        await using var app = await new Factory(probe, disabled: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var setup = Setup<FirstSetup>(lifecycle);
        Assert.Equal(DataChannelSetupState.Disabled, setup.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartSetupAsync(setup.Id, TestContext.Current.CancellationToken));
        Assert.Empty(probe.Constructed);
    }

    [Fact]
    public async Task StartSetup_WhenChannelIdConflicts_ShouldLeaveRunningSetupIntact()
    {
        var probe = new Probe { DuplicateSecond = true };
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        await lifecycle.StartSetupAsync(Setup<FirstSetup>(lifecycle).Id, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartSetupAsync(Setup<SecondSetup>(lifecycle).Id, TestContext.Current.CancellationToken));
        Assert.Equal(["first"], probe.Open.Keys);
        Assert.Equal(DataChannelSetupState.Running, Setup<FirstSetup>(lifecycle).State);
        Assert.Equal(DataChannelSetupState.Failed, Setup<SecondSetup>(lifecycle).State);
    }

    [Fact]
    public async Task StartSetup_WhenHttpMappingIsRequired_ShouldRejectBeforeInitializingEndpoints()
    {
        var probe = new Probe { HttpEndpoint = true };
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartSetupAsync(Setup<FirstSetup>(lifecycle).Id, TestContext.Current.CancellationToken));
        Assert.Contains("startup-time HTTP", error.Message);
        Assert.Empty(probe.Open);
        Assert.Empty(app.Services.GetRequiredService<IDataChannelManager>().FetchAll());
    }

    [Fact]
    public async Task SetupEndpoints_WhenManual_ShouldListHeldEntriesWithoutCommandRoutes()
    {
        await using var app = await new Factory(new Probe()).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var id = Uri.EscapeDataString(Setup<FirstSetup>(lifecycle).Id);
        using var listed = await client.GetAsync("/channel-setups", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.Contains(nameof(FirstSetup), await listed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        foreach (var command in new[] { "start", "stop", "restart" })
        {
            using var response = await client.PostAsync($"/channel-setups/{id}/{command}", null, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task TcpSetup_WhenExplicitlyStoppedAndRestarted_ShouldReleaseAndReopenListener()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var probe = new Probe { TcpEndpoint = true };
        await using var app = await new Factory(probe).CreateAsync(cancellationToken: deadline.Token);
        var lifecycle = app.Services.GetRequiredService<IDataChannelLifecycle>();
        var manager = app.Services.GetRequiredService<IDataChannelManager>();
        var id = Setup<FirstSetup>(lifecycle).Id;
        await lifecycle.StartSetupAsync(id, deadline.Token);
        var endpoint = Assert.IsType<TcpServerEndpoint>(manager.Fetch("first")!.Pipe.PeerEndpoint);
        var address = Assert.IsType<IPEndPoint>(endpoint.LocalEndpoint);
        using (var peer = new TcpClient()) await peer.ConnectAsync(address.Address, address.Port, deadline.Token);
        await lifecycle.StopSetupAsync(id, deadline.Token);
        Assert.Null(endpoint.LocalEndpoint);
        using (var rebound = new TcpListener(address)) { rebound.Start(); }
        await lifecycle.RestartSetupAsync(id, deadline.Token);
        var reopened = Assert.IsType<IPEndPoint>(endpoint.LocalEndpoint);
        using (var peer = new TcpClient()) await peer.ConnectAsync(reopened.Address, reopened.Port, deadline.Token);
        Assert.Equal(1, probe.SetupCalls);
    }

    private static DataChannelSetupSnapshot Setup<T>(IDataChannelLifecycle lifecycle) =>
        lifecycle.GetSetups().Single(setup => setup.ImplementationType == typeof(T).FullName);

    public sealed class Probe
    {
        public ConcurrentQueue<string> Constructed { get; } = new();
        public ConcurrentDictionary<string, bool> Open { get; } = new();
        public ConcurrentQueue<CancellationToken> CleanupTokens { get; } = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<string, int> Starts { get; } = new();
        public TaskCompletionSource TailBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool AddTail;
        public bool FailFirst;
        public bool FailTail;
        public bool BlockTail;
        public int SetupCalls;
        public bool AddFailingChannel;
        public bool Fail;
        public bool BlockInitialization;
        public bool DuplicateSecond;
        public bool HttpEndpoint;
        public bool TcpEndpoint;
    }

    public sealed class FirstSetup : IDataChannelSetup
    {
        private readonly Probe _probe;
        public FirstSetup(Probe probe) { _probe = probe; probe.Constructed.Enqueue(nameof(FirstSetup)); }
        public void Setup(IDataChannelRegistrar channels)
        {
            _probe.SetupCalls++;
            if (_probe.TcpEndpoint)
                channels.Add(new ChannelOptions
                {
                    Id = "first", Flow = ChannelFlow.LocalToPeer,
                    Local = new WriterEndpoint<TcpWrite>(),
                    Peer = new TcpServerOptions
                    {
                        IsServer = true,
                        ServerAddress = new("first", new ConnectedExtend { Address = Tuple.Create("127.0.0.1", 0) })
                    }
                });
            else channels.Add(Declaration("first", _probe.HttpEndpoint));
            if (_probe.AddFailingChannel) channels.Add(Declaration("failure"));
            if (_probe.AddTail) channels.Add(Declaration("tail"));
        }
    }

    public sealed class SecondSetup : IDataChannelSetup
    {
        private readonly Probe _probe;
        public SecondSetup(Probe probe) { _probe = probe; probe.Constructed.Enqueue(nameof(SecondSetup)); }
        public void Setup(IDataChannelRegistrar channels) =>
            channels.Add(Declaration(_probe.DuplicateSecond ? "first" : "second"));
    }

    private static ChannelOptions Declaration(string id, bool http = false) => new()
    {
        Id = id, Flow = ChannelFlow.LocalToPeer, Local = new WriterEndpoint<string>(),
        Peer = http ? new ProbeOptions<HttpEndpoint>() : new ProbeOptions<ProbeEndpoint>()
    };

    public sealed class ProbeOptions<T> : TransportOptions<T, string, string> where T : ProbeEndpoint;

    public class ProbeEndpoint : CommunicationEndpointBase<string, string>
    {
        private readonly Probe probe;
        public ProbeEndpoint(ProbeOptions<ProbeEndpoint> _, Probe probe) => this.probe = probe;
        protected ProbeEndpoint(Probe probe) => this.probe = probe;

        public override async Task InitAsync(CancellationToken cancellationToken = default)
        {
            probe.Starts.AddOrUpdate(Pipe.Id, 1, (_, count) => count + 1);
            probe.Open[Pipe.Id] = true;
            if (Pipe.Id == "tail" && probe.BlockTail)
            {
                probe.TailBlocked.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            if (Pipe.Id == "first" && probe.FailFirst || Pipe.Id == "tail" && probe.FailTail)
                throw new IOException("peer failed");
            probe.Entered.TrySetResult();
            if (probe.BlockInitialization) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (Pipe.Id == "failure" && probe.Fail) throw new IOException("test initialization failed");
        }
        public override Task DisposeAsync(CancellationToken cancellationToken = default)
        {
            probe.CleanupTokens.Enqueue(cancellationToken);
            if (Pipe is not null) probe.Open.TryRemove(Pipe.Id, out _);
            return Task.CompletedTask;
        }
    }

    public sealed class HttpEndpoint : ProbeEndpoint, IApplicationBuilderConfigurable
    {
        public HttpEndpoint(ProbeOptions<HttpEndpoint> _, Probe probe) : base(probe) { }
        public void ConfigApplicationBuilder(IApplicationBuilder app) => throw new InvalidOperationException("HTTP mapping must not execute.");
        public void ConfigEndpoints(IApplicationBuilder app) => throw new InvalidOperationException("HTTP mapping must not execute.");
    }

    public sealed class ForbiddenWorker : IHostedService
    {
        public ForbiddenWorker() => throw new InvalidOperationException("Unrelated worker must remain held.");
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Factory(Probe probe, bool disabled = false, bool automatic = false) : MonicaTestApplicationFactory<DataChannelLifecycleTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            base.ConfigureHost(builder);
            builder.Configuration["Application:AutonomousWork"] = automatic.ToString();
            if (!automatic) builder.Services.AddHostedService<ForbiddenWorker>();
        }
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(DataChannelPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            if (disabled) builder.AddModule<DisabledAuthority, DisabledOptions>();
            builder.AddDataChannel(options => options.InitThreadCount = 1).UseManagementApi()
                .UseNetworkTransport().UseSetup<FirstSetup>().UseSetup<SecondSetup>();
        }
        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton(probe);
        }
    }

    public sealed class DisabledAuthority : MonicaModule<DisabledOptions>, IApplicationCompositionModule
    {
        public void PrepareApplication(IMonicaBuilder builder, IHostApplicationBuilder hostBuilder) => Application.SetTypeActivationPolicy(new DisabledPolicy());
        public void RegisterApplication(IMonicaBuilder builder, IHostApplicationBuilder hostBuilder) { }
    }
    public sealed class DisabledOptions : ModuleOptions<DisabledAuthority>;
    private sealed class DisabledPolicy : ITypeActivationPolicy
    {
        public ActivationMode GetActivation(Type implementationType, TypeActivationKind kind, Type? registrationOwner = null) =>
            kind == TypeActivationKind.DataChannel ? ActivationMode.Disabled : kind == TypeActivationKind.HostedService ? ActivationMode.Manual : ActivationMode.Automatic;
        public void EnsureCanExecuteRequest(Type requestType) { }
        public string? GetWorkloadOwner(Type implementationType, Type? registrationOwner = null) => "remote-owner";
    }
}
