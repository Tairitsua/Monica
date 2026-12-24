using System.Diagnostics;
using Monica.Core.ObservableInstance.Models;
using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Middlewares;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.Default;
using Monica.DataChannel.Services;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Pipeline;

public sealed class ChannelPipelineTests
{
    [Fact]
    public async Task UntypedDelivery_WhenReceiverFails_ShouldCorrelateOnlyTheOwningRegistrationAndActivity()
    {
        var token = TestContext.Current.CancellationToken;
        var scenario = new DataChannelScenario();
        scenario.Channels.Add(new ScenarioChannel { Id = "orders:second" });
        scenario.Primary.Inner.FailReceive = true;
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: token);
        var channels = application.Services.GetRequiredService<IDataChannelManager>();
        var first = channels.Fetch(scenario.Primary.Id)!;
        var second = channels.Fetch("orders:second")!;
        var monitor = application.Services.GetRequiredService<IExceptionMonitor>();
        Activity? delivery = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Monica.DataChannel",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (Equals(first.Pipe.InstanceId, activity.GetTagItem("channel.instance.id"))) delivery = activity;
            }
        };
        ActivitySource.AddActivityListener(listener);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.SendDataFromOuterAsync("bad", token));
        await second.SendDataFromOuterAsync("accepted", token);
        Assert.NotNull(delivery);
        Assert.Equal(ActivityStatusCode.Error, delivery.Status);
        var entry = Assert.Single(monitor.Read(first.Id, first.Pipe.InstanceId, true).Entries);
        Assert.Equal(delivery.TraceId.ToHexString(), entry.TraceId);
        Assert.Equal(delivery.SpanId.ToHexString(), entry.SpanId);
        Assert.Equal(typeof(ScenarioInnerEndpoint).FullName, entry.ComponentType);
        Assert.Equal(0, monitor.Read(second.Id, second.Pipe.InstanceId).Total);
    }

    [Fact]
    public async Task Reinitialize_WhenAnEndpointFailsThenRecoversAndFailsAgain_ShouldRetireEachActualAttemptAccurately()
    {
        var scenario = new DataChannelScenario();
        scenario.Primary.Outer.Initialization = _ => throw new InvalidOperationException("Initial endpoint failure.");
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var failed = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        failed.IsInitialized.Should().BeFalse();
        failed.IsInitializing.Should().BeFalse();
        failed.IsNotAvailable.Should().BeTrue();
        failed.TotalExceptionCount.Should().Be(1);
        Assert.DoesNotContain("Initial endpoint failure.", failed.InitializationError);
        var entry = Assert.Single(ResultAssertions.Success(await facade.GetChannelExceptionsAsync(failed.Id, 1,
            scope.CancellationToken, failed.RegistrationId)).Exceptions);
        Assert.Equal("Initial endpoint failure.", entry.Message);
        Assert.Equal(typeof(ScenarioOuterEndpoint).FullName, entry.ComponentType);

        scenario.Primary.Outer.Initialization = _ => Task.CompletedTask;
        var recovered = await facade.ReInitializeChannelAsync(scenario.Primary.Id, scope.CancellationToken);
        recovered.Status.Should().Be(ResultStatus.Ok);
        recovered.Message.Should().Contain("reinitialized successfully");
        var ready = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        ready.IsInitialized.Should().BeTrue();
        ready.RegistrationId.Should().Be(failed.RegistrationId);
        ready.IsInitializing.Should().BeFalse();
        ready.IsNotAvailable.Should().BeFalse();
        ready.TotalExceptionCount.Should().Be(1, "recovering does not clear retained or lifetime exceptions");

        scenario.Primary.Outer.Initialization = _ => throw new InvalidOperationException("Later endpoint failure.");
        var failedRetry = await facade.ReInitializeChannelAsync(scenario.Primary.Id, scope.CancellationToken);
        failedRetry.Status.Should().Be(ResultStatus.BadRequest);
        failedRetry.Message.Should().Be("Failed to reinitialize the channel.");
        var after = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        after.IsInitialized.Should().BeFalse();
        after.IsInitializing.Should().BeFalse();
        after.IsNotAvailable.Should().BeTrue();
        after.TotalExceptionCount.Should().Be(2);
        scenario.Primary.Outer.InitializationCalls.Should().Be(3);
    }

    [Fact]
    public async Task Reinitialize_WhenAnEndpointReportsUnavailability_ShouldKeepItUntilTheNextHealthyAttempt()
    {
        var scenario = new DataChannelScenario();
        var id = scenario.Primary.Id;
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var channel = scope.Resolve<IDataChannelManager>().Fetch(id)!;
        scenario.Primary.Outer.Initialization = _ =>
        {
            channel.Pipe.IsNotAvailable = true;
            return Task.CompletedTask;
        };

        (await facade.ReInitializeChannelAsync(id, scope.CancellationToken)).Status.Should().Be(ResultStatus.Ok);
        var reported = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        reported.IsInitialized.Should().BeTrue();
        reported.IsNotAvailable.Should().BeTrue();

        scenario.Primary.Outer.Initialization = _ => Task.CompletedTask;
        (await facade.ReInitializeChannelAsync(id, scope.CancellationToken)).Status.Should().Be(ResultStatus.Ok);
        channel.Pipe.IsNotAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task Reinitialize_WhenAnotherAttemptIsPending_ShouldRejectConcurrentCallAndPropagateAdmittedCancellation()
    {
        var scenario = new DataChannelScenario();
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Primary.Outer.Initialization = async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var pending = facade.ReInitializeChannelAsync(scenario.Primary.Id, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
            var initializing = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
            initializing.IsInitializing.Should().BeTrue();
            initializing.IsInitialized.Should().BeFalse();
            var rejected = await facade.ReInitializeChannelAsync(scenario.Primary.Id, scope.CancellationToken);
            rejected.Status.Should().Be(ResultStatus.BadRequest);
            rejected.Message.Should().Be("Failed to reinitialize the channel.");
            pending.IsCompleted.Should().BeFalse();
            scenario.Primary.Outer.InitializationCalls.Should().Be(2, "a rejected attempt never calls an endpoint");

            cancellation.Cancel();
            var canceled = () => pending;
            await canceled.Should().ThrowAsync<OperationCanceledException>();
            var retired = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
            retired.IsInitializing.Should().BeFalse();
            retired.IsInitialized.Should().BeFalse();
            retired.IsNotAvailable.Should().BeTrue();
            scenario.Primary.Outer.Initialization = _ => Task.CompletedTask;
            (await facade.ReInitializeChannelAsync(scenario.Primary.Id, scope.CancellationToken)).Status.Should().Be(ResultStatus.Ok);
        }
        finally
        {
            release.TrySetResult();
            cancellation.Cancel();
            try { await pending; }
            catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task Reinitialize_WhenATransientEndpointFailsStartup_ShouldRetryItsActualInitializationAndExposeDeclaredIdentity()
    {
        var scenario = new DataChannelScenario();
        scenario.Channels.Clear();
        var channel = new ScenarioChannel { TransientOuter = true, TransientDebugger = true };
        channel.Outer.Initialization = _ => throw new InvalidOperationException("Transient endpoint failed.");
        scenario.Channels.Add(channel);
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<DataChannelFacade>();
        var capture = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        capture.OuterEndpoint.IsTransient.Should().BeTrue();
        capture.OuterEndpoint.TypeName.Should().Contain(nameof(TransientScenarioOuterEndpoint));
        capture.OuterEndpoint.AssemblyQualifiedName.Should().Be(typeof(TransientScenarioOuterEndpoint).AssemblyQualifiedName);
        capture.OuterEndpoint.Metadata.CaptureError.Should().BeNull();
        capture.OuterEndpoint.Metadata.Json.Should().BeNull();
        var debugger = capture.Middlewares.Single();
        debugger.IsTransient.Should().BeTrue();
        debugger.CanDebugMessages.Should().BeFalse();
        debugger.Type.Should().Be(global::Monica.DataChannel.Models.PipelineComponentKind.InfoDisplayMiddleware);
        var transientAction = await facade.GetMiddlewareByKeyAsync<MessageDebuggerMiddleware>(channel.Id, debugger.ComponentKey);
        transientAction.Status.Should().Be(ResultStatus.BadRequest);
        transientAction.Message.Should().Contain("unavailable");
        transientAction.Data.Should().BeNull();

        channel.Outer.Initialization = _ => Task.CompletedTask;
        var retry = await facade.ReInitializeChannelAsync(channel.Id, scope.CancellationToken);
        retry.Status.Should().Be(ResultStatus.Ok);
        retry.Message.Should().Contain("reinitialized successfully");
        channel.Outer.InitializationCalls.Should().Be(2, "a failed transient initialization must not latch success");
        var after = ResultAssertions.Success(await facade.GetChannelsStatusAsync(scope.CancellationToken)).Single();
        after.IsInitialized.Should().BeTrue();
        after.IsNotAvailable.Should().BeFalse();
        after.TotalExceptionCount.Should().Be(1);
    }

    [Fact]
    public async Task Send_WhenTransformAndConfigurationStagesCoexist_ShouldKeepActualTransformOrderInBothDirections()
    {
        var scenario = new DataChannelScenario();
        scenario.Primary.Middlewares.AddRange([new AppendMiddleware("|first"), new ConfigurationMiddleware(), new AppendMiddleware("|second")]);
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var channel = scope.Resolve<IDataChannelManager>().Fetch(scenario.Primary.Id)!;
        await channel.SendDataFromInnerAsync("inner", TestContext.Current.CancellationToken);
        await channel.SendDataFromOuterAsync("outer", TestContext.Current.CancellationToken);
        scenario.Primary.Outer.Receipts.Should().Equal("inner|first|second");
        scenario.Primary.Inner.Receipts.Should().Equal("outer|first|second");

        var components = ResultAssertions.Success(await scope.Resolve<DataChannelFacade>().GetChannelsStatusAsync(scope.CancellationToken)).Single().Middlewares;
        components.Select(component => component.Stage).Should().Equal(PipelineComponentStage.EndpointConfiguration,
            PipelineComponentStage.Transform, PipelineComponentStage.Transform);
        components.Select(component => component.Ordinal).Should().Equal(0, 0, 1);
        components[0].TypeName.Should().Contain(nameof(ConfigurationMiddleware));
    }

    [Fact]
    public async Task Reinitialize_WhenRollbackFails_ShouldRetryOnlyTheUnreleasedEndpointBeforeReopening()
    {
        var token = TestContext.Current.CancellationToken;
        var behavior = new LifecycleBehavior();
        await using var application = await new LifecycleApplicationFactory(behavior).CreateAsync(cancellationToken: token);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("lifecycle")!;
        var opening = new IOException("Cannot open the receiver.");
        var closing = new IOException("Cannot release the receiver.");
        behavior.InitializeOuter = _ =>
        {
            behavior.DisposeOuter = _ => throw closing;
            throw opening;
        };

        var failure = await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(token));
        Assert.Contains(opening, failure.Flatten().InnerExceptions);
        Assert.Contains(closing, failure.Flatten().InnerExceptions);
        Assert.Contains("Channel cleanup failed", channel.Pipe.CaptureInitializationState().Error);
        Assert.False(channel.Pipe.IsInitialized);
        behavior.InitializeOuter = _ =>
        {
            behavior.Events.Enqueue("opened");
            return Task.CompletedTask;
        };
        behavior.Events.Clear();
        await Assert.ThrowsAsync<AggregateException>(() => channel.ReInitialize(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => channel.SendDataFromInnerAsync("held", token));
        Assert.Equal(["dispose-outer"], behavior.Events);

        behavior.DisposeOuter = _ => Task.CompletedTask;
        await channel.ReInitialize(token);
        Assert.Equal(["dispose-outer", "dispose-outer", "opened"], behavior.Events);
        Assert.True(channel.Pipe.IsInitialized);
        Assert.Null(channel.Pipe.CaptureInitializationState().Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_WhenTransientCleanupFails_ShouldRetainItsOwnerAndRequireConfirmedRelease(bool scopeFails)
    {
        var token = TestContext.Current.CancellationToken;
        var lifetimes = new List<TransientLifetime>();
        await using var services = new ServiceCollection().AddScoped(_ =>
        {
            var lifetime = new TransientLifetime();
            lifetimes.Add(lifetime);
            return lifetime;
        }).BuildServiceProvider();
        var proxy = Assert.IsAssignableFrom<ICommunicationEndpoint>(
            TransientProxy.CreateEndpointProxy(services, typeof(TransientLifecycleEndpoint), ChannelSide.Outer));
        await proxy.InitAsync(token);
        var owner = Assert.Single(lifetimes);
        owner.FailScope = scopeFails;
        owner.FailEndpoint = !scopeFails;

        if (scopeFails)
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.DisposeAsync(token));
            Assert.Contains("Restart the host", failure.Message);
            owner.FailScope = false;
            await Assert.ThrowsAsync<InvalidOperationException>(() => proxy.InitAsync(token));
            Assert.Equal(1, owner.ScopeReleases);
            Assert.Single(lifetimes);
            return;
        }

        await Assert.ThrowsAsync<IOException>(() => proxy.DisposeAsync(token));
        await Assert.ThrowsAsync<IOException>(() => proxy.InitAsync(token));
        Assert.Single(lifetimes);
        Assert.Equal(0, owner.ScopeReleases);
        owner.FailEndpoint = false;
        await proxy.InitAsync(token);
        Assert.Equal(3, owner.EndpointReleases);
        Assert.Equal(1, owner.ScopeReleases);
        Assert.Equal(2, lifetimes.Count);
        await proxy.DisposeAsync(token);
        Assert.Equal(1, lifetimes[1].ScopeReleases);
    }

    private sealed class TransientLifetime : IAsyncDisposable
    {
        public bool FailScope { get; set; }
        public bool FailEndpoint { get; set; }
        public int ScopeReleases { get; private set; }
        public int EndpointReleases { get; set; }
        public ValueTask DisposeAsync()
        {
            ScopeReleases++;
            if (FailScope) throw new IOException("Scope release failed.");
            return default;
        }
    }

    private sealed class TransientLifecycleEndpoint(TransientLifetime lifetime) : DefaultChannelEndpoint, ITransientChannelComponent
    {
        public override Task DisposeAsync(CancellationToken cancellationToken = default)
        {
            lifetime.EndpointReleases++;
            if (lifetime.FailEndpoint) throw new IOException("Endpoint release failed.");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Shutdown_WhenInitializationIsAdmitted_ShouldCancelThenDrainCleanupAndRetireThePipeline()
    {
        var behavior = new LifecycleBehavior();
        await using var application = await new LifecycleApplicationFactory(behavior)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("lifecycle")!;
        var initializer = application.Services.GetServices<IHostedService>().OfType<DataChannelInitializerService>().Single();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        behavior.InitializeOuter = async token =>
        {
            behavior.Events.Enqueue("initialization-entered");
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        behavior.DisposeOuter = async _ =>
        {
            if (!entered.Task.IsCompleted) return;
            cleanupEntered.TrySetResult();
            await releaseCleanup.Task;
        };

        var initialization = channel.ReInitialize(TestContext.Current.CancellationToken);
        Task? shutdown = null;
        try
        {
            await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
            shutdown = initializer.StopAsync(TestContext.Current.CancellationToken);
            await cleanupEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            shutdown.IsCompleted.Should().BeFalse();
            channel.Pipe.IsInitializing.Should().BeTrue();
            releaseCleanup.TrySetResult();
            var cancelled = () => initialization;
            await cancelled.Should().ThrowAsync<OperationCanceledException>();
            await shutdown.WaitAsync(TestContext.Current.CancellationToken);

            behavior.Events.Should().NotContain("initialization-completed");
            behavior.Events.TakeLast(2).Should().Equal("dispose-outer", "dispose-inner");
            var eventCount = behavior.Events.Count;
            channel.Pipe.IsInitializing.Should().BeFalse();
            channel.Pipe.IsInitialized.Should().BeFalse();
            channel.Pipe.IsNotAvailable.Should().BeTrue();
            var rejected = () => channel.ReInitialize(TestContext.Current.CancellationToken);
            await rejected.Should().ThrowAsync<ObjectDisposedException>();
            behavior.Events.Should().HaveCount(eventCount, "terminal host disposal cannot reopen endpoints");
        }
        finally
        {
            releaseCleanup.TrySetResult();
            try { await initialization; }
            catch (OperationCanceledException) { }
            if (shutdown is not null) await shutdown;
        }
    }

    [Fact]
    public async Task Reinitialize_WhenCancelled_ShouldReleaseEndpointsWithoutCancelledCleanupAndAllowRetry()
    {
        var behavior = new LifecycleBehavior();
        await using var application = await new LifecycleApplicationFactory(behavior)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("lifecycle")!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        behavior.InitializeOuter = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var initialization = channel.ReInitialize(cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
            cancellation.Cancel();
            var cancelled = () => initialization;
            await cancelled.Should().ThrowAsync<OperationCanceledException>();

            behavior.Events.Should().Equal("dispose-outer", "dispose-inner", "dispose-outer", "dispose-inner");
            behavior.CleanupTokens.Should().OnlyContain(token => !token.CanBeCanceled);
            channel.Pipe.IsInitializing.Should().BeFalse();
            channel.Pipe.IsInitialized.Should().BeFalse();
            channel.Pipe.IsNotAvailable.Should().BeTrue();

            behavior.InitializeOuter = _ => Task.CompletedTask;
            await channel.ReInitialize(TestContext.Current.CancellationToken);
            channel.Pipe.IsInitialized.Should().BeTrue();
            channel.Pipe.IsNotAvailable.Should().BeFalse();
        }
        finally
        {
            cancellation.Cancel();
            try { await initialization; }
            catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task Shutdown_WhenAnEndpointFails_ShouldReleaseBothEndpointsAndPreserveFailureOnRepeatedShutdown()
    {
        var behavior = new LifecycleBehavior();
        await using var application = await new LifecycleApplicationFactory(behavior)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var channel = application.Services.GetRequiredService<IDataChannelManager>().Fetch("lifecycle")!;
        var initializer = application.Services.GetServices<IHostedService>().OfType<DataChannelInitializerService>().Single();
        var endpointFailure = new InvalidOperationException("The outer endpoint failed to stop.");
        behavior.DisposeOuter = _ => throw endpointFailure;

        await initializer.StopAsync(TestContext.Current.CancellationToken);
        await initializer.StopAsync(TestContext.Current.CancellationToken);

        var setup = application.Services.GetRequiredService<IDataChannelLifecycle>().GetSetups().Single();
        setup.State.Should().Be(DataChannelSetupState.Failed);
        setup.Error.Should().Contain("Channel cleanup failed").And.NotContain(endpointFailure.Message);
        behavior.Events.Should().Equal("dispose-outer", "dispose-inner");
        channel.Pipe.IsInitialized.Should().BeFalse();
        channel.Pipe.IsNotAvailable.Should().BeTrue();
        var firstFailure = await Assert.ThrowsAsync<AggregateException>(() => channel.Pipe.DisposeAsync());
        firstFailure.Flatten().InnerExceptions.Should().ContainSingle().Which.Should().BeSameAs(endpointFailure);
        Assert.Same(firstFailure, await Assert.ThrowsAsync<AggregateException>(() => channel.Pipe.DisposeAsync()));
        var rejected = () => channel.ReInitialize(TestContext.Current.CancellationToken);
        await rejected.Should().ThrowAsync<ObjectDisposedException>();
    }

    public sealed class LifecycleBehavior
    {
        public Func<CancellationToken, Task> InitializeOuter { get; set; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> DisposeOuter { get; set; } = _ => Task.CompletedTask;
        public ConcurrentQueue<string> Events { get; } = new();
        public ConcurrentQueue<CancellationToken> CleanupTokens { get; } = new();

        public Task DisposeAsync(string side, CancellationToken cancellationToken)
        {
            Events.Enqueue($"dispose-{side}");
            CleanupTokens.Enqueue(cancellationToken);
            return side == "outer" ? DisposeOuter(cancellationToken) : Task.CompletedTask;
        }
    }

    public sealed class LifecycleInnerEndpoint(LifecycleBehavior behavior) : DefaultChannelEndpoint
    {
        public override Task DisposeAsync(CancellationToken cancellationToken = default) => behavior.DisposeAsync("inner", cancellationToken);
    }

    public sealed class LifecycleOuterEndpoint(LifecycleBehavior behavior) : DefaultChannelEndpoint
    {
        public override Task InitAsync(CancellationToken cancellationToken = default) => behavior.InitializeOuter(cancellationToken);
        public override Task DisposeAsync(CancellationToken cancellationToken = default) => behavior.DisposeAsync("outer", cancellationToken);
    }

    public sealed class LifecycleSetup : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar registrar) => registrar.Add("lifecycle", pipeline => pipeline
            .SetOuterEndpoint<LifecycleOuterEndpoint>().SetInnerEndpoint<LifecycleInnerEndpoint>());
    }

    private sealed class LifecycleApplicationFactory(LifecycleBehavior behavior)
        : MonicaTestApplicationFactory<LifecycleOuterEndpoint>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.DataChannel");

        protected override void ConfigureMonica(IMonicaBuilder builder) => builder.AddDataChannel().UseSetup<LifecycleSetup>();

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton(behavior);
        }
    }
}
