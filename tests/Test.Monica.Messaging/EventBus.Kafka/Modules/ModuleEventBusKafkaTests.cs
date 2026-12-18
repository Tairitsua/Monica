using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Facades;
using Monica.EventBus.Kafka.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Modules;

/// <summary>
/// Verifies the Kafka management facade through host-owned composition.
/// </summary>
public sealed class ModuleEventBusKafkaTests
{
    private const string EXTERNAL_CLUSTER_ID = "externally-managed/上海?revision=2026#inspection%25";

    [Fact]
    public async Task AddEventBusKafka_WhenHostsHaveDifferentVisibleClusters_ShouldReturnIsolatedIntegrationSnapshots()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var emptyApplication = await new KafkaManagementTestApplicationFactory().CreateAsync(
            cancellationToken: cancellationToken);
        await using var externalApplication = await new KafkaManagementTestApplicationFactory(includeExternalCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        await using var emptyScope = emptyApplication.CreateScope(cancellationToken);
        await using var externalScope = externalApplication.CreateScope(cancellationToken);
        var emptyEnvelope = await emptyScope.Resolve<KafkaConsoleFacade>().GetIntegrationAsync(cancellationToken);
        emptyEnvelope.Status.Should().Be(ResultStatus.Ok);
        emptyEnvelope.Message.Should().BeNullOrEmpty();
        emptyEnvelope.Data.Should().NotBeNull();
        var emptySnapshot = emptyEnvelope.Data!;
        emptySnapshot.Mode.Should().Be(KafkaIntegrationMode.NotConfigured);
        emptySnapshot.PrimaryClusterId.Should().BeNull();
        emptySnapshot.Capabilities.Should().Be(KafkaConsoleCapabilities.None);

        var externalEnvelope = await externalScope.Resolve<KafkaConsoleFacade>().GetIntegrationAsync(cancellationToken);
        externalEnvelope.Status.Should().Be(ResultStatus.Ok);
        externalEnvelope.Message.Should().BeNullOrEmpty();
        externalEnvelope.Data.Should().NotBeNull();
        var externalSnapshot = externalEnvelope.Data!;
        externalSnapshot.Mode.Should().Be(KafkaIntegrationMode.ManagementOnly);
        externalSnapshot.PrimaryClusterId.Should().Be(EXTERNAL_CLUSTER_ID);
        externalSnapshot.Capabilities.Should().Be(KafkaConsoleCapabilities.None);
    }

    [Fact]
    public async Task AddEventBusKafka_WhenTopicCredentialsAreExternal_ShouldFailBeforeBrokerAccess()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new KafkaManagementTestApplicationFactory(includeExternalCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        await using var scope = application.CreateScope(cancellationToken);
        var envelope = await scope.Resolve<KafkaConsoleFacade>().ReadTopicMessagesAsync(
            new KafkaTopicMessagesRequest
            {
                ClusterId = EXTERNAL_CLUSTER_ID,
                TopicName = "module-test.preview",
                MaxMessages = 1
            }, cancellationToken);

        envelope.Status.Should().Be(ResultStatus.BadRequest);
        envelope.Message.Should().NotBeNullOrWhiteSpace();
        envelope.Message.Should().Be("Failed to read Kafka topic messages");
        envelope.Data.Should().BeNull();
    }

    [Fact]
    public async Task UseKafkaProvider_WhenOnlyTheRuntimeClusterIsDeclared_ShouldReportNoOverride()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new KafkaManagementTestApplicationFactory(includeRuntimeCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        await using var scope = application.CreateScope(cancellationToken);
        var envelope = await scope.Resolve<KafkaConsoleFacade>().ListClustersAsync(cancellationToken);
        envelope.Status.Should().Be(ResultStatus.Ok);
        envelope.Message.Should().BeNullOrEmpty();
        var cluster = envelope.Data.Should().ContainSingle().Which;
        cluster.Config.ClusterId.Should().Be("runtime-kafka");
        cluster.Ownership.Should().Be(KafkaClusterOwnership.RuntimeOwned);
        cluster.OverridesDefinition.Should().BeFalse();
    }

    [Fact]
    public async Task Integration_WhenLocalRoutesOverlap_ShouldMatchOnlyWithinAnIdentifiedClusterAndRemoveStoppedRoutes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new KafkaManagementTestApplicationFactory(includeRuntimeCluster: true, includeAlias: true)
            .CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var facade = scope.Resolve<KafkaConsoleFacade>();
        var bindings = app.Services.GetRequiredService<KafkaRuntimeBindings>();
        var explicitRoute = new KafkaRuntimeBinding("runtime-kafka", "127.0.0.1:1", "Plaintext", "sync", "shared-group", "channel-1");
        using var stopped = bindings.Register(explicitRoute);
        using var replacement = bindings.Register(explicitRoute);
        using var ambiguous = bindings.Register(explicitRoute with { ClusterId = null, ChannelId = "ambiguous" });
        using var unique = bindings.Register(explicitRoute with { ClusterId = null, BootstrapServers = "other:2", ChannelId = "output", GroupId = null });
        stopped.Dispose();

        async Task<KafkaIntegrationSnapshot> Capture()
        {
            var result = await facade.GetIntegrationAsync(token);
            result.Status.Should().Be(ResultStatus.Ok);
            return result.Data!;
        }
        var snapshot = await Capture();
        Assert.True(snapshot.EventBusRegistered);
        Assert.Equal(KafkaIntegrationMode.EventBusAndDataChannel, snapshot.Mode);
        Assert.Equal("runtime-kafka", Assert.Single(snapshot.Bindings, b => b.ChannelId == "channel-1").ClusterId);
        Assert.Null(Assert.Single(snapshot.Bindings, b => b.ChannelId == "ambiguous").ClusterId);
        var output = Assert.Single(snapshot.Bindings, b => b.ChannelId == "output");
        Assert.Equal("secondary", output.ClusterId);
        Assert.Null(output.GroupId);
        replacement.Dispose();
        Assert.DoesNotContain((await Capture()).Bindings, b => b.ChannelId == "channel-1");
    }

    private sealed class KafkaManagementTestApplicationFactory(bool includeExternalCluster = false, bool includeRuntimeCluster = false, bool includeAlias = false)
        : MonicaTestApplicationFactory<ModuleEventBusKafka>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(KafkaPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            var management = builder.AddKafkaManagement();
            if (includeRuntimeCluster)
            {
                builder.AddEventBusKafka().UseKafkaProvider(new KafkaClusterConfig
                {
                    ClusterId = "runtime-kafka",
                    DisplayName = "Runtime Kafka",
                    BootstrapServers = "127.0.0.1:1"
                });
            }

            if (includeAlias)
            {
                management.AddConfiguredCluster(new KafkaClusterConfig { ClusterId = "alias", BootstrapServers = "127.0.0.1:1" });
                management.AddConfiguredCluster(new KafkaClusterConfig { ClusterId = "secondary", BootstrapServers = "other:2" });
            }

            if (includeExternalCluster)
            {
                management.AddConfiguredCluster(new KafkaClusterConfig
                {
                    ClusterId = EXTERNAL_CLUSTER_ID,
                    DisplayName = "External credentials",
                    CredentialsManagedExternally = true
                });
            }
        }
    }
}
