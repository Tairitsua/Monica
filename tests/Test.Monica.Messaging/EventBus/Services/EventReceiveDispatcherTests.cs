using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Abstractions.Handlers;
using Monica.EventBus.Annotations;
using Monica.EventBus.Models;
using Monica.EventBus.Services.Support;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.EventBus.Services;

public sealed class EventReceiveDispatcherTests
{
    [Fact]
    public async Task Discovery_WhenOwnersAreDeclared_ShouldPreferInheritedOverrideAndPreserveUnownedHandler()
    {
        await using var application = await new OwnershipFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        var subscriptions = application.Services.GetRequiredService<IEventSubscriptionRegistry>().GetAll().ToArray();

        subscriptions.Single(subscription => subscription.HandlerType == typeof(PolicyOwnedHandler))
            .WorkloadOwner.Should().Be("policy-owner");
        subscriptions.Single(subscription => subscription.HandlerType == typeof(ExplicitOwnedHandler))
            .WorkloadOwner.Should().Be("explicit-owner");
        subscriptions.Single(subscription => subscription.HandlerType == typeof(UnownedHandler))
            .WorkloadOwner.Should().BeNull();
        Assert.DoesNotContain(subscriptions, subscription => subscription.ServiceKey == "local");
    }

    [Fact]
    public async Task DispatchAsync_WhenCombinedHostOwnsSeveralConsumers_ShouldDispatchOnlyToIntendedOwner()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var dispatcher = application.Services.GetRequiredService<IEventReceiveDispatcher>();
        var recorder = application.Services.GetRequiredService<DeliveryRecorder>();
        var message = CreateMessage();

        await dispatcher.DispatchAsync(message, "policy-owner", token);
        recorder.Owners.Should().Equal("policy-owner");
        await dispatcher.DispatchAsync(message, "explicit-owner", token);
        recorder.Owners.Should().Equal("policy-owner", "explicit-owner");
        await dispatcher.DispatchAsync(message, workloadOwner: null, token);
        recorder.Owners.Should().Equal("policy-owner", "explicit-owner", "unowned");
        recorder.Metadata.Should().AllSatisfy(metadata =>
        {
            metadata.MessageId.Should().Be("original-message");
            metadata.Source.Should().Be("original-source");
            metadata.EventName.Should().Be("receiver.owned");
        });
    }

    [Fact]
    public async Task DispatchAsync_WhenSharedAndInstanceReceiversUseTheSameOwner_ShouldSeparateDeliveries()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var registry = app.Services.GetRequiredService<IEventSubscriptionRegistry>();
        var local = await registry.SubscribeAsync(new EventSubscriptionDescriptor
        {
            EventType = typeof(OwnershipNotice),
            TopicName = "receiver.owned",
            WorkloadOwner = "policy-owner",
            ReceiveOnEachInstance = true,

            HandlerFactory = new IocEventHandlerFactory(
                app.Services.GetRequiredService<IServiceScopeFactory>(), typeof(ExplicitOwnedHandler))
        }, token);
        var dispatcher = app.Services.GetRequiredService<IEventReceiveDispatcher>();
        var recorder = app.Services.GetRequiredService<DeliveryRecorder>();
        Assert.NotNull(local.ReceiverInstanceId);
        await dispatcher.DispatchAsync(CreateMessage(), "policy-owner", token);
        recorder.Owners.Should().Equal("policy-owner");
        await dispatcher.DispatchAsync(CreateMessage(), "policy-owner", token, local.ReceiverInstanceId);
        recorder.Owners.Should().Equal("policy-owner", "explicit-owner");
    }

    [Fact]
    public async Task LocalPublish_WhenExternalOwnersExist_ShouldRetainLocalDispatch()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        await using var scope = application.CreateScope(token);

        var bus = scope.Resolve<IServiceProvider>().GetRequiredKeyedService<IEventBus>("local");
        await using var subscription = await bus.SubscribeAsync<OwnershipNotice>((_, _) =>
        {
            application.Services.GetRequiredService<DeliveryRecorder>().Owners.Add("local");
            return Task.CompletedTask;
        });
        await bus.PublishAsync(new OwnershipNotice("local"), cancellationToken: token);

        application.Services.GetRequiredService<DeliveryRecorder>().Owners.Should().Equal("local");
    }

    [Fact]
    public async Task SubscribeAsync_WhenTypedSubscriptionIsExplicit_ShouldInferOwnerAndPreserveDescriptorOverride()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var registry = application.Services.GetRequiredService<IEventSubscriptionRegistry>();
        await registry.UnsubscribeWhereAsync(subscription => subscription.Locality == EventTransportLocality.CrossHost, token);
        await using var scope = application.CreateScope(token);
        var bus = scope.Resolve<IEventBus>();
        var policySubscription = await bus.SubscribeAsync<OwnershipNotice, PolicyOwnedHandler>();
        var annotatedSubscription = await bus.SubscribeAsync<OwnershipNotice, ExplicitOwnedHandler>();
        policySubscription.WorkloadOwner.Should().Be("policy-owner");
        annotatedSubscription.WorkloadOwner.Should().Be("explicit-owner");

        var overriddenSubscription = await registry.SubscribeAsync(new EventSubscriptionDescriptor
        {
            EventType = typeof(OwnershipNotice),
            TopicName = "receiver.owned",
            WorkloadOwner = "descriptor-owner",

            HandlerFactory = new IocEventHandlerFactory(
                application.Services.GetRequiredService<IServiceScopeFactory>(), typeof(PolicyOwnedHandler))
        }, token);
        overriddenSubscription.WorkloadOwner.Should().Be("descriptor-owner");

        await application.Services.GetRequiredService<IEventReceiveDispatcher>()
            .DispatchAsync(CreateMessage(), "explicit-owner", token);
        application.Services.GetRequiredService<DeliveryRecorder>().Owners.Should().Equal("explicit-owner");
        await registry.UnsubscribeWhereAsync(subscription => subscription.Locality == EventTransportLocality.CrossHost, token);
    }

    [Fact]
    public async Task DispatchAsync_WhenIntendedOwnerWasRemoved_ShouldFailWithoutInvokingAnotherOwner()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var registry = application.Services.GetRequiredService<IEventSubscriptionRegistry>();
        var dispatcher = application.Services.GetRequiredService<IEventReceiveDispatcher>();
        var subscription = registry.GetAll().Single(item => item.WorkloadOwner == "policy-owner");
        await registry.UnsubscribeAsync(subscription.Id, token);

        await Assert.ThrowsAsync<EventDeliveryNotAcceptedException>(() =>
            dispatcher.DispatchAsync(CreateMessage(), "policy-owner", token));

        application.Services.GetRequiredService<DeliveryRecorder>().Owners.Should().BeEmpty();
    }

    [Fact]
    public async Task DispatchAsync_WhenNoDistributedReceiversRemain_ShouldFailDelivery()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var registry = application.Services.GetRequiredService<IEventSubscriptionRegistry>();
        await registry.UnsubscribeWhereAsync(subscription => subscription.Locality == EventTransportLocality.CrossHost, token);

        await Assert.ThrowsAsync<EventDeliveryNotAcceptedException>(() => application.Services
            .GetRequiredService<IEventReceiveDispatcher>().DispatchAsync(CreateMessage(), token));
    }

    [Fact]
    public async Task DispatchAsync_WhenCancellationOccursInHandler_ShouldFailAfterHandlerReturns()
    {
        await using var application = await new OwnershipFactory().CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();
        application.Services.GetRequiredService<DeliveryRecorder>().AfterDelivery = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => application.Services
            .GetRequiredService<IEventReceiveDispatcher>()
            .DispatchAsync(CreateMessage(), "policy-owner", cancellation.Token));
    }

    [Fact]
    public async Task SubscriptionLifecycle_WhenOwnersShareTopic_ShouldRetainWorstHealthUntilFailedOwnerIsRemoved()
    {
        var token = TestContext.Current.CancellationToken;
        await using var application = await new OwnershipFactory().CreateAsync(cancellationToken: token);
        var registry = application.Services.GetRequiredService<IEventSubscriptionRegistry>();
        var statusStore = application.Services.GetRequiredService<ITopicSubscriptionStatusStore>();
        var probe = application.Services.GetRequiredService<OwnerSubscriptionProbe>();
        using var observation = registry.Subscribe(probe);
        foreach (var subscription in registry.GetAll().ToArray())
        {
            probe.OnNext(new EventSubscriptionChange(EventSubscriptionChangeType.Added, subscription, DateTime.UtcNow));
        }

        probe.CreatedOwners.Should().BeEquivalentTo(new string?[] { "policy-owner", "explicit-owner", null });
        probe.ChangeState("policy-owner", TopicSubscriptionRuntimeState.Blocked);
        probe.ChangeState("explicit-owner", TopicSubscriptionRuntimeState.Recovering);
        probe.ChangeState("explicit-owner", TopicSubscriptionRuntimeState.Healthy);
        var blocked = statusStore.Get(null, "receiver.owned")!;
        Assert.Equal(TopicSubscriptionRuntimeState.Blocked, blocked.State);
        Assert.Contains("policy-owner", blocked.StateMessage);
        Assert.Equal(0, blocked.RecoveryCount);
        Assert.False(registry.GetAll().Single(s => s.WorkloadOwner == "policy-owner").IsTransportReady);
        Assert.True(registry.GetAll().Single(s => s.WorkloadOwner == "explicit-owner").IsTransportReady);
        probe.ChangeState("policy-owner", TopicSubscriptionRuntimeState.Failed);
        probe.ChangeState("explicit-owner", TopicSubscriptionRuntimeState.Healthy);
        statusStore.Get(null, "receiver.owned")!.State.Should().Be(TopicSubscriptionRuntimeState.Failed);

        await using var scope = application.Services.CreateAsyncScope();
        var localBus = scope.ServiceProvider.GetRequiredKeyedService<IEventBus>("local");
        await using var local = await localBus.SubscribeAsync<OwnershipNotice, PolicyOwnedHandler>();
        Assert.Equal(EventTransportLocality.InProcess, local.Locality);

        RuntimeResource[] ReadResources() => application.Services.GetServices<IRuntimeResourceSource>()
            .SelectMany(source => source.GetResources()).Where(resource => resource.Kind == "EventSubscription").ToArray();
        var resources = ReadResources();
        var worker = Assert.Single(resources, item => item.RoleId == "worker");
        Assert.Equal(RuntimeResourceHealth.Unhealthy, worker.Health);
        Assert.Equal(RuntimeResourceHealth.Healthy, Assert.Single(resources, item => item.RoleId == "explicit").Health);
        Assert.Contains(resources, item => item.RoleId is null && item.ResourceType == typeof(UnownedHandler));
        Assert.DoesNotContain(resources, item => item.InstanceKey == "local");
        Assert.Empty(application.Services.GetRequiredService<DeliveryRecorder>().Owners);

        var failedSubscription = registry.GetAll().Single(subscription =>
            subscription.Locality == EventTransportLocality.CrossHost && subscription.WorkloadOwner == "policy-owner");
        Assert.Equal(failedSubscription.Id.ToString(), worker.InstanceId);
        await registry.UnsubscribeAsync(failedSubscription.Id, token);
        Assert.DoesNotContain(ReadResources(), item => item.InstanceId == worker.InstanceId);
        statusStore.Get(null, "receiver.owned")!.State.Should().Be(TopicSubscriptionRuntimeState.Healthy);
        probe.ChangeState("policy-owner", TopicSubscriptionRuntimeState.Failed);
        statusStore.Get(null, "receiver.owned")!.State.Should().Be(TopicSubscriptionRuntimeState.Healthy);

        await registry.UnsubscribeWhereAsync(subscription => subscription.Locality == EventTransportLocality.CrossHost, token);
        statusStore.Get(null, "receiver.owned")!.State.Should().Be(TopicSubscriptionRuntimeState.Stopped);
        await Assert.ThrowsAsync<EventDeliveryNotAcceptedException>(() => probe.DeliverAsync(CreateMessage(), "policy-owner", token));
    }

    private static EventMessage CreateMessage()
        => new(new EventDeliveryMetadata("original-message", "original-source", "receiver.owned", "receiver.owned",
                null, "original-parent", null), Encoding.UTF8.GetBytes("{\"value\":\"payload\"}"));

    private sealed class OwnershipFactory : MonicaTestApplicationFactory<OwnershipNotice>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            static type => type == typeof(PolicyOwnedHandler) || type == typeof(ExplicitOwnedHandler) ||
                type == typeof(UnownedHandler);

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddEventBus().UseNoOp().UseInProcess("local");
            builder.AddHostedService();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            var productionGateway = services.Single(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IEventBus));
            base.ConfigureServices(services);
            services.RemoveAll<IEventBus>();
            services.Add(productionGateway);
            services.AddSingleton<ITypeActivationPolicy, OwnershipPolicy>();
            services.AddSingleton<IRolePlacement, OwnershipPolicy>();
            services.AddSingleton<DeliveryRecorder>();
            services.AddSingleton<OwnerSubscriptionProbe>();
        }
    }

    private sealed class OwnershipPolicy : ITypeActivationPolicy, IRolePlacement
    {
        public string? GetRoleId(Type type, Type? owner = null) =>
            type == typeof(PolicyOwnedHandler) ? "worker" : type == typeof(ExplicitOwnedHandler) ? "explicit" : null;
        public bool IsRoleActive(string roleId) => true;
        public IReadOnlyList<string> GetAssignedRoles(IReadOnlyList<string> requiredByRoles) => requiredByRoles;
        public ActivationMode GetActivation(Type implementationType, TypeActivationKind kind, Type? registrationOwner = null) => ActivationMode.Automatic;
        public void EnsureCanExecuteRequest(Type requestType) { }
        public string? GetWorkloadOwner(Type implementationType, Type? registrationOwner = null)
            => implementationType == typeof(UnownedHandler) ? null : "policy-owner";
    }

    public sealed class DeliveryRecorder
    {
        public List<string> Owners { get; } = [];
        public List<EventDeliveryMetadata> Metadata { get; } = [];
        public Action? AfterDelivery { get; set; }

        public void Record(string owner, IEventDeliveryContext delivery)
        {
            Owners.Add(owner);
            if (delivery.Current is { } metadata) Metadata.Add(metadata);
            AfterDelivery?.Invoke();
        }
    }

    [EventName("receiver.owned")]
    public sealed record OwnershipNotice(string Value);

    public sealed class PolicyOwnedHandler(DeliveryRecorder recorder, IEventDeliveryContext delivery)
        : IEventHandler<OwnershipNotice>
    {
        public Task HandleEventAsync(OwnershipNotice eventData, CancellationToken cancellationToken)
        {
            recorder.Record("policy-owner", delivery);
            return Task.CompletedTask;
        }
    }

    [EventSubscriptionOwner("explicit-owner")]
    public abstract class ExplicitOwnerBase : IEventHandler<OwnershipNotice>
    {
        public abstract Task HandleEventAsync(OwnershipNotice eventData, CancellationToken cancellationToken);
    }

    public sealed class ExplicitOwnedHandler(DeliveryRecorder recorder, IEventDeliveryContext delivery) : ExplicitOwnerBase
    {
        public override Task HandleEventAsync(OwnershipNotice eventData, CancellationToken cancellationToken)
        {
            recorder.Record("explicit-owner", delivery);
            return Task.CompletedTask;
        }
    }

    public sealed class UnownedHandler(DeliveryRecorder recorder, IEventDeliveryContext delivery)
        : IEventHandler<OwnershipNotice>
    {
        public Task HandleEventAsync(OwnershipNotice eventData, CancellationToken cancellationToken)
        {
            recorder.Record("unowned", delivery);
            return Task.CompletedTask;
        }
    }

    private sealed class OwnerSubscriptionProbe(
        IEventSubscriptionRegistry registry,
        IEventReceiveDispatcher dispatcher,
        ITopicSubscriptionStatusStore statusStore,
        IOptions<ModuleHostedServiceOption> hostedOptions,
        IServiceScopeFactory scopeFactory,
        ILogger<OwnerSubscriptionProbe> logger)
        : EventBusSubscriptionHostedServiceBase(registry, dispatcher, statusStore,
            hostedOptions, scopeFactory, logger, serviceKey: null)
    {
        public List<string?> CreatedOwners { get; } = [];
        public List<string?> RemovedOwners { get; } = [];
        protected override bool GroupSubscriptionsByWorkloadOwner => true;

        public void ChangeState(string? owner, TopicSubscriptionRuntimeState state)
            => ReportSubscriptionState(new SubscriptionGroup("receiver.owned", owner), state, "Owner probe");

        public Task DeliverAsync(EventMessage message, string? owner, CancellationToken token)
            => HandleExternalMessageAsync(message, token, owner);

        protected override Task CreateExternalSubscriptionForTopicAsync(SubscriptionGroup group, Type eventType, CancellationToken cancellationToken)
        {
            CreatedOwners.Add(group.WorkloadOwner);
            ReportSubscriptionState(group, TopicSubscriptionRuntimeState.Healthy, "Probe subscribed");
            return Task.CompletedTask;
        }

        protected override Task RemoveExternalSubscriptionForTopicAsync(SubscriptionGroup group, CancellationToken cancellationToken)
        {
            RemovedOwners.Add(group.WorkloadOwner);
            return Task.CompletedTask;
        }
    }
}
