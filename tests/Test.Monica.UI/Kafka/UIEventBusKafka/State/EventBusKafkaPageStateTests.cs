using Microsoft.Extensions.Logging.Abstractions;
using Monica.Testing.Authorization;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Monica.EventBus.Kafka.Abstractions;
using Monica.EventBus.Kafka.Facades;
using Monica.Kafka.UI.Localization;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services;
using Monica.Kafka.UI.UIEventBusKafka.State;
using Monica.Kafka;
using Monica.Modules;
using Monica.Kafka.UI.UIEventBusKafka.Workspaces;
using NSubstitute;
using Xunit;

namespace Test.Monica.Kafka.UI.UIEventBusKafka.State;

/// <summary>
/// Exercises routed workspace state with real console services and controlled broker boundaries.
/// </summary>
public sealed class EventBusKafkaPageStateTests
{
    [Fact]
    public async Task Initialize_WhenRequestedClusterIsMissing_ShouldKeepExactIdentityWithoutDefaultFallback()
    {
        const string requested = "missing:flight/上海?region=APAC&revision=2026#inspection%25";
        await using var fixture = new StateFixture(new InMemoryKafkaConsoleRepository(), External("configured"));

        await fixture.State.InitializeAsync(requested, TestContext.Current.CancellationToken);

        fixture.State.SelectedClusterId.Should().Be(requested);
        fixture.State.RequestedClusterId.Should().Be(requested);
        fixture.State.IsSelectedClusterUnavailable.Should().BeTrue();
        fixture.State.SelectedCluster.Should().BeNull();
        fixture.State.CanAdminSelectedCluster.Should().BeFalse();
        fixture.State.HasDashboardSnapshot.Should().BeFalse();
        fixture.State.HasLoadedTopics.Should().BeFalse();
        fixture.State.HasLoadedConsumerGroups.Should().BeFalse();
        fixture.State.LatestPerformance.Should().BeNull();
    }

    [Fact]
    public async Task Initialize_WhenRequestedCredentialsAreExternal_ShouldKeepConfigurationWithoutInventingBrokerEvidence()
    {
        const string requested = "external:flight/上海?region=APAC#v2%25";
        await using var fixture = new StateFixture(new InMemoryKafkaConsoleRepository(), External(requested));

        await fixture.State.InitializeAsync(requested, TestContext.Current.CancellationToken);

        fixture.State.SelectedClusterId.Should().Be(requested);
        fixture.State.IsSelectedClusterUnavailable.Should().BeFalse();
        fixture.State.SelectedCluster!.Config.CredentialsManagedExternally.Should().BeTrue();
        fixture.State.CanAdminSelectedCluster.Should().BeFalse();
        fixture.State.HasDashboardSnapshot.Should().BeFalse();
        fixture.State.HasLoadedTopics.Should().BeFalse();
        fixture.State.HasLoadedConsumerGroups.Should().BeFalse();
        fixture.State.LatestPerformance.Should().BeNull();
        fixture.State.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task Initialize_WhenNoIdentityWasRequested_ShouldRetainExplicitConnectionTestDefault()
    {
        var untested = new KafkaClusterConfig
        {
            ClusterId = "primary", DisplayName = "Primary", BootstrapServers = "invalid:not-a-port"
        };
        await using var fixture = new StateFixture(new InMemoryKafkaConsoleRepository(), untested);

        await fixture.State.InitializeAsync(TestContext.Current.CancellationToken);

        fixture.State.SelectedClusterId.Should().Be("primary");
        fixture.State.RequestedClusterId.Should().BeNull();
        fixture.State.SelectedCluster!.ErrorMessage.Should().BeNull("configuration listing must not manufacture a probe");
        fixture.State.CanAdminSelectedCluster.Should().BeFalse();
        fixture.State.HasDashboardSnapshot.Should().BeFalse();
        fixture.State.HasLoadedTopics.Should().BeFalse();
    }

    [Fact]
    public async Task Initialize_WhenExactDirectProbeFailsValidation_ShouldReportFailureWithoutAnEmptyInventory()
    {
        var untested = new KafkaClusterConfig
        {
            ClusterId = "primary", DisplayName = "Primary", BootstrapServers = "invalid:not-a-port"
        };
        await using var fixture = new StateFixture(new InMemoryKafkaConsoleRepository(), untested);

        await fixture.State.InitializeAsync("primary", TestContext.Current.CancellationToken);

        fixture.State.SelectedClusterId.Should().Be("primary");
        fixture.State.SelectedCluster!.IsReachable.Should().BeFalse();
        fixture.State.SelectedCluster.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        fixture.State.ErrorMessage.Should().Be(fixture.State.SelectedCluster.ErrorMessage);
        fixture.State.HasLoadedTopics.Should().BeFalse();
        fixture.State.HasLoadedConsumerGroups.Should().BeFalse();
        fixture.State.HasDashboardSnapshot.Should().BeFalse();
    }

    [Fact]
    public async Task UpsertClusterAsync_WhenOnlyRedactedCredentialsChange_ShouldInvalidatePriorSuccessfulProbe()
    {
        var token = TestContext.Current.CancellationToken;
        var repository = new InMemoryKafkaConsoleRepository();
        var cluster = new KafkaClusterConfig
        {
            ClusterId = "primary", DisplayName = "Primary", BootstrapServers = "broker.invalid:9092",
            SecurityProtocol = "SaslSsl", SaslMechanism = "Plain",
            SaslUsername = "original-user", SaslPassword = "original-secret", UpdatedAt = DateTimeOffset.MinValue
        };
        await using var fixture = new StateFixture(repository, cluster);
        await fixture.State.InitializeAsync(token);
        var previous = fixture.State.SelectedCluster!;
        previous.IsReachable = true;
        previous.HasTopicInventory = true;
        previous.HasConsumerGroupInventory = true;
        var edit = previous.Config.Clone();
        edit.SaslPassword = "replacement-secret";

        var saved = await fixture.State.UpsertClusterAsync(edit, token);

        saved.Should().BeTrue();
        fixture.State.SelectedCluster!.IsReachable.Should().BeFalse();
        fixture.State.SelectedCluster.HasTopicInventory.Should().BeFalse();
        fixture.State.SelectedCluster.HasConsumerGroupInventory.Should().BeFalse();
        fixture.State.SelectedCluster.Config.UpdatedAt.Should().NotBe(previous.Config.UpdatedAt);
        fixture.State.SelectedCluster.Config.SaslUsername.Should().BeNull();
        fixture.State.SelectedCluster.Config.SaslPassword.Should().BeNull();
        fixture.State.CanAdminSelectedCluster.Should().BeFalse();
        (await repository.GetClusterAsync("primary", token))!.SaslPassword.Should().Be("replacement-secret");
    }

    [Fact]
    public async Task Initialize_WhenConfigurationReadIgnoresCancellation_ShouldDrainWithoutPublishingItsLateEvidence()
    {
        var repository = new DeferredRepository();
        await using var fixture = new StateFixture(repository, External("configured"));
        var initialIntegration = fixture.State.Integration;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var load = fixture.State.InitializeAsync("configured", lifetime.Token);
        await repository.Admitted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await lifetime.CancelAsync();
        load.IsCompleted.Should().BeFalse("the actual repository read still needs drainage");

        repository.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);

        fixture.State.Integration.Should().BeSameAs(initialIntegration);
        fixture.State.HasLoadedConfiguration.Should().BeFalse();
        fixture.State.Clusters.Should().BeEmpty();
        fixture.State.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task Capture_WhenOnlyJmxConfigurationExists_ShouldNotClaimCollectedJmxOrVerifiedMetadata()
    {
        var cluster = External("primary");
        cluster.JmxEndpoint = "http://configuration-only.invalid/jmx";
        await using var fixture = new StateFixture(new InMemoryKafkaConsoleRepository(), cluster);

        var snapshot = await fixture.Performance.CaptureAsync("primary", TestContext.Current.CancellationToken);

        snapshot.IncludesJmxMetrics.Should().BeFalse();
        snapshot.HasMetadataSnapshot.Should().BeFalse();
        snapshot.Message.Should().NotBeNullOrWhiteSpace();
        snapshot.TotalRetainedMessageCount.Should().BeNull();
        snapshot.MessageWriteRatePerSecond.Should().BeNull();
        snapshot.MessageConsumeRatePerSecond.Should().BeNull();
    }

    [Fact]
    public async Task Navigate_WhenGroupsAreVerified_ShouldReuseInventoryAndLeaveConfigurationFreeOfBrokerReads()
    {
        var token = TestContext.Current.CancellationToken;
        const string id = "primary";
        var (sessions, admin, offsets) = CreateSessions(id, token);

        await using var prerender = sessions.Create(KafkaWorkspace.ConsumerGroups);
        await prerender.State.InitializeAsync(id, null, interactive: false, token);
        admin.ReceivedCalls().Should().BeEmpty();
        var config = new KafkaWorkbenchConfiguration(prerender.State.Integration, prerender.State.Clusters);

        await using var groups = sessions.Create(KafkaWorkspace.ConsumerGroups);
        await groups.State.InitializeAsync(id, config, interactive: true, token);
        groups.State.ConsumerGroups.Should().ContainSingle(group => group.GroupId == "orders");
        groups.State.HasLoadedTopics.Should().BeFalse();
        admin.ReceivedCalls().Select(call => call.GetMethodInfo().Name).Should().Equal(
            nameof(IKafkaAdminProvider.TestConnectionAsync), nameof(IKafkaAdminProvider.ListConsumerGroupsAsync));
        offsets.ReceivedCalls().Should().BeEmpty();
        admin.ClearReceivedCalls();

        await using var configuration = sessions.Create(KafkaWorkspace.Clusters);
        await configuration.State.InitializeAsync(id, token);
        await configuration.State.LoadSupplementalEvidenceAsync(token);
        configuration.State.SelectedCluster!.ConsumerGroupCount.Should().Be(1);
        await using var revisit = sessions.Create(KafkaWorkspace.ConsumerGroups);
        await revisit.State.InitializeAsync(id, token);
        revisit.State.ConsumerGroups.Should().ContainSingle();
        admin.ReceivedCalls().Should().BeEmpty();
        offsets.ReceivedCalls().Should().BeEmpty();

        await revisit.State.RefreshAsync(token);
        await admin.Received(1).TestConnectionAsync(Arg.Any<KafkaClusterConfig>(), token);
        await admin.Received(1).ListConsumerGroupsAsync(Arg.Any<KafkaClusterConfig>(), token);
    }

    [Fact]
    public async Task Navigate_WhenProbeHasExpired_ShouldRecheckTheBrokerAndReplaceItsInventory()
    {
        var token = TestContext.Current.CancellationToken;
        const string id = "primary";
        var (sessions, admin, _) = CreateSessions(id, token);
        await using var first = sessions.Create(KafkaWorkspace.ConsumerGroups);
        await first.State.InitializeAsync(id, token);
        first.State.SelectedCluster!.CapturedAt = DateTimeOffset.UtcNow - KafkaClusterEvidence.Lifetime - TimeSpan.FromSeconds(1);
        admin.ClearReceivedCalls();
        admin.ListConsumerGroupsAsync(Arg.Any<KafkaClusterConfig>(), token)
            .Returns(Task.FromResult<IReadOnlyList<KafkaConsumerGroupSummary>>([]));

        await using var revisit = sessions.Create(KafkaWorkspace.ConsumerGroups);
        await revisit.State.InitializeAsync(id, token);

        revisit.State.HasLoadedConsumerGroups.Should().BeTrue();
        revisit.State.ConsumerGroups.Should().BeEmpty();
        await admin.Received(1).TestConnectionAsync(Arg.Any<KafkaClusterConfig>(), token);
        await admin.Received(1).ListConsumerGroupsAsync(Arg.Any<KafkaClusterConfig>(), token);
    }

    [Fact]
    public async Task LoadTopics_WhenWatermarksArePending_ShouldDisplayDefinitionsAndReuseCompletedEvidenceOnRevisit()
    {
        var token = TestContext.Current.CancellationToken;
        const string id = "primary";
        var (sessions, admin, offsets) = CreateSessions(id, token);
        admin.ListTopicsAsync(Arg.Any<KafkaClusterConfig>(), token)
            .Returns(Task.FromResult<IReadOnlyList<KafkaTopicSummary>>([new() { TopicName = "orders", Partitions = 1 }]));
        var capture = new TaskCompletionSource<IReadOnlyList<KafkaTopicBacklogSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        offsets.CaptureTopicBacklogsAsync(Arg.Any<KafkaClusterConfig>(), Arg.Any<IReadOnlyList<KafkaTopicSummary>>(), token)
            .Returns(capture.Task);

        await using var topics = sessions.Create(KafkaWorkspace.Topics);
        await topics.State.InitializeAsync(id, token);
        var initial = topics.State.Topics.Should().ContainSingle().Subject;
        initial.TopicName.Should().Be("orders");
        offsets.ReceivedCalls().Should().BeEmpty();

        var supplement = topics.State.LoadSupplementalEvidenceAsync(token);
        supplement.IsCompleted.Should().BeFalse();
        initial.RetainedMessageCount.Should().BeNull();
        capture.SetResult([new() { TopicName = "orders", TotalRetainedMessageCount = 42 }]);
        await supplement;
        topics.State.Topics.Single().RetainedMessageCount.Should().Be(42);

        admin.ClearReceivedCalls();
        offsets.ClearReceivedCalls();
        await using var revisit = sessions.Create(KafkaWorkspace.Topics);
        await revisit.State.InitializeAsync(id, token);
        await revisit.State.LoadSupplementalEvidenceAsync(token);
        revisit.State.Topics.Single().RetainedMessageCount.Should().Be(42);
        admin.ReceivedCalls().Should().BeEmpty();
        offsets.ReceivedCalls().Should().BeEmpty();
    }

    private static (KafkaWorkbenchSessionFactory Sessions, IKafkaAdminProvider Admin, IKafkaOffsetMetricsProvider Offsets)
        CreateSessions(string id, CancellationToken token)
    {
        var options = Options.Create(new ModuleKafkaManagementOption());
        options.Value.ConfiguredClusters.Add(new KafkaClusterConfig { ClusterId = id, BootstrapServers = "broker.example:9092" });
        var repository = new InMemoryKafkaConsoleRepository();
        var admin = Substitute.For<IKafkaAdminProvider>();
        admin.TestConnectionAsync(Arg.Any<KafkaClusterConfig>(), token)
            .Returns(new KafkaConnectionTestResult { Brokers = [new KafkaBrokerInfo()] });
        admin.ListConsumerGroupsAsync(Arg.Any<KafkaClusterConfig>(), token)
            .Returns(Task.FromResult<IReadOnlyList<KafkaConsumerGroupSummary>>([new() { GroupId = "orders" }]));
        var clusters = new KafkaClusterService(repository, admin, options,
            (_, _) => Task.FromResult(KafkaBootstrapEndpointProbeResult.Success("broker.example:9092")));
        var integration = new KafkaIntegrationService(clusters, options);
        var performance = new KafkaPerformanceService(clusters, admin, null!, null!, repository);
        var offsets = Substitute.For<IKafkaOffsetMetricsProvider>();
        var topics = new KafkaTopicService(clusters, admin, offsets, null!);
        var facade = new KafkaConsoleFacade(TestPermissions.AllowAll(), NullLogger<KafkaConsoleFacade>.Instance, integration, clusters, new KafkaDashboardService(integration, clusters, performance),
            topics, new KafkaConsumerGroupService(clusters, admin, null!), performance);
        return (new KafkaWorkbenchSessionFactory(facade, Options.Create(new ModuleEventBusKafkaUIOption()), new KeyLocalizer()), admin, offsets);
    }

    private static KafkaClusterConfig External(string id) => new()
    {
        ClusterId = id, DisplayName = id, BootstrapServers = "configuration-only.invalid:9092",
        CredentialsManagedExternally = true
    };

    private sealed class StateFixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();
        private readonly KafkaPerformancePollingState _polling;

        public StateFixture(IKafkaConsoleRepository repository, params KafkaClusterConfig[] clusters)
        {
            var kafkaOptions = new ModuleKafkaManagementOption();
            kafkaOptions.ConfiguredClusters.AddRange(clusters);
            var options = Options.Create(kafkaOptions);
            var clusterService = new KafkaClusterService(repository, null!, new KafkaBootstrapEndpointProbe(options), options);
            var integration = new KafkaIntegrationService(clusterService, options);
            Performance = new KafkaPerformanceService(clusterService, null!, null!, null!, repository);
            var dashboard = new KafkaDashboardService(integration, clusterService, Performance);
            var facade = new KafkaConsoleFacade(TestPermissions.AllowAll(), NullLogger<KafkaConsoleFacade>.Instance, integration, clusterService, dashboard, null!, null!, Performance);
            _polling = new KafkaPerformancePollingState(facade, Options.Create(new ModuleEventBusKafkaUIOption
            {
                EnablePerformanceAutoRefresh = false
            }));
            State = new EventBusKafkaPageState(facade, _polling, new KeyLocalizer());
        }

        public EventBusKafkaPageState State { get; }
        public KafkaPerformanceService Performance { get; }

        public async ValueTask DisposeAsync()
        {
            await _polling.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    private sealed class KeyLocalizer : IStringLocalizer<EventBusKafkaResource>
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => new(name, name);
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }

    private sealed class DeferredRepository : IKafkaConsoleRepository
    {
        private readonly InMemoryKafkaConsoleRepository _inner = new();
        public TaskCompletionSource Admitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<KafkaClusterConfig>> GetClustersAsync(CancellationToken cancellationToken = default)
        {
            Admitted.TrySetResult();
            await Release.Task;
            return [];
        }

        public Task<KafkaClusterConfig?> GetClusterAsync(string clusterId, CancellationToken cancellationToken = default) =>
            _inner.GetClusterAsync(clusterId, cancellationToken);
        public Task UpsertClusterAsync(KafkaClusterConfig cluster, CancellationToken cancellationToken = default) =>
            _inner.UpsertClusterAsync(cluster, cancellationToken);
        public Task DeleteClusterAsync(string clusterId, CancellationToken cancellationToken = default) =>
            _inner.DeleteClusterAsync(clusterId, cancellationToken);
        public Task ReplacePerformanceSnapshotAsync(KafkaPerformanceSnapshot snapshot, CancellationToken cancellationToken = default) =>
            _inner.ReplacePerformanceSnapshotAsync(snapshot, cancellationToken);
        public Task<KafkaPerformanceSnapshot?> GetLatestPerformanceSnapshotAsync(string clusterId, CancellationToken cancellationToken = default) =>
            _inner.GetLatestPerformanceSnapshotAsync(clusterId, cancellationToken);
    }
}
