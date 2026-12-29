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
using Monica.DataChannel;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Services;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.DataChannel.Support;
using Xunit;

namespace Test.Monica.DataChannel.Pipeline;

public sealed class ChannelPipelineTests
{
    [Fact]
    public async Task Delivery_WhenReceiverFails_ShouldCorrelateOnlyTheOwningRegistrationAndActivity()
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => Assert.IsType<ScenarioPeerEndpoint>(first.Pipe.PeerEndpoint).InjectAsync("bad", token));
        await Assert.IsType<ScenarioPeerEndpoint>(second.Pipe.PeerEndpoint).InjectAsync("accepted", token);
        Assert.NotNull(delivery);
        Assert.Equal(ActivityStatusCode.Error, delivery.Status);
        var entry = Assert.Single(monitor.Read(first.Id, first.Pipe.InstanceId, true).Entries);
        Assert.Equal(delivery.TraceId.ToHexString(), entry.TraceId);
        Assert.Equal(delivery.SpanId.ToHexString(), entry.SpanId);
        Assert.Equal(typeof(ScenarioReceiver).FullName, entry.ComponentType);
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
        Assert.Equal(typeof(ScenarioPeerEndpoint).FullName, entry.ComponentType);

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
    public async Task Duplex_CompilesIndependentOrderedStepsForEachDirection()
    {
        var scenario = new DataChannelScenario();
        scenario.Primary.ToLocal.Add(Middleware.Use<AppendMiddleware>(new AppendOptions("|in")));
        scenario.Primary.ToPeer.AddRange([Middleware.Use<AppendMiddleware>(new AppendOptions("|first")),
            Middleware.Use<AppendMiddleware>(new AppendOptions("|second"))]);
        var token = TestContext.Current.CancellationToken;
        await using var application = await new DataChannelTestApplicationFactory(scenario).CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);
        var manager = scope.Resolve<IDataChannelManager>();
        var channel = manager.Fetch(scenario.Primary.Id)!;
        scenario.Primary.ToPeer.Clear();
        await manager.GetWriter<string>(channel.Id).WriteAsync("local", token);
        await Assert.IsType<ScenarioPeerEndpoint>(channel.Pipe.PeerEndpoint).InjectAsync("peer", token);
        scenario.Primary.Outer.Receipts.Should().Equal("local|first|second");
        scenario.Primary.Inner.Receipts.Should().Equal("peer|in");

        var facade = scope.Resolve<DataChannelFacade>();
        var row = Assert.Single(ResultAssertions.Success(await facade.GetChannelsStatusAsync(token)));
        row.Middlewares.Select(component => component.Direction).Should().Equal(
            ChannelFlow.PeerToLocal, ChannelFlow.LocalToPeer, ChannelFlow.LocalToPeer);
        row.Middlewares.Select(component => component.Ordinal).Should().Equal(0, 0, 1);
        Assert.All(row.Middlewares, component => Assert.Null(component.RegisteredOptions));
        var details = ResultAssertions.Success(await facade.GetChannelDetailsAsync(row.Id, row.RegistrationId, token));
        Assert.Contains("|second", details.Middlewares[2].RegisteredOptions!.Json);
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => Assert.IsType<LifecyclePeerEndpoint>(channel.Pipe.PeerEndpoint).InjectAsync("held", token));
        Assert.Equal(["dispose-outer"], behavior.Events);

        behavior.DisposeOuter = _ => Task.CompletedTask;
        await channel.ReInitialize(token);
        Assert.Equal(["dispose-outer", "dispose-outer", "opened"], behavior.Events);
        Assert.True(channel.Pipe.IsInitialized);
        Assert.Null(channel.Pipe.CaptureInitializationState().Error);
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
        var endpointFailure = new InvalidOperationException("The peer endpoint failed to stop.");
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

    public sealed class LifecycleOptions<T>(LifecycleBehavior behavior) : TransportOptions<T, string, string>
        where T : CommunicationEndpointBase<string, string>
    {
        internal LifecycleBehavior Behavior { get; } = behavior;
    }

    public sealed class LifecycleLocalEndpoint(LifecycleOptions<LifecycleLocalEndpoint> options) : CommunicationEndpointBase<string, string>
    {
        public override Task DisposeAsync(CancellationToken token = default) => options.Behavior.DisposeAsync("inner", token);
    }

    public sealed class LifecyclePeerEndpoint(LifecycleOptions<LifecyclePeerEndpoint> options) : CommunicationEndpointBase<string, string>
    {
        public Task InjectAsync(string message, CancellationToken token) => DeliverMessageAsync(message, token);
        public override Task InitAsync(CancellationToken token = default) => options.Behavior.InitializeOuter(token);
        public override Task DisposeAsync(CancellationToken token = default) => options.Behavior.DisposeAsync("outer", token);
    }

    public sealed class LifecycleSetup(LifecycleBehavior behavior) : IDataChannelSetup
    {
        public void Setup(IDataChannelRegistrar registrar) => registrar.Add(new ChannelOptions
        {
            Id = "lifecycle", Flow = ChannelFlow.Duplex,
            Local = new LifecycleOptions<LifecycleLocalEndpoint>(behavior),
            Peer = new LifecycleOptions<LifecyclePeerEndpoint>(behavior)
        });
    }

    private sealed class LifecycleApplicationFactory(LifecycleBehavior behavior)
        : MonicaTestApplicationFactory<LifecyclePeerEndpoint>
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
