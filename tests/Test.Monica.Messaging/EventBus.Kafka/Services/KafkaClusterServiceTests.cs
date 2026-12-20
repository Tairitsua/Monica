using System.Text.Json;
using Microsoft.Extensions.Options;
using Monica.EventBus.Kafka.Abstractions;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services;
using Monica.Modules;
using NSubstitute;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Services;

public sealed class KafkaClusterServiceTests
{
    [Fact]
    public async Task ListClustersAsync_WhenHostAlsoClaimsTheRuntimeIdentity_ShouldRetainActualRuntimeTargetAndRedactCredentials()
    {
        var runtime = Cluster("runtime", "runtime.example:9092");
        var options = new ModuleKafkaManagementOption();
        options.ConfiguredClusters.Add(Cluster("runtime", "configured.example:9092"));
        var service = CreateService(options, runtime);

        var summaries = await service.ListClustersAsync(TestContext.Current.CancellationToken);
        var summary = Assert.Single(summaries);
        var privateConfiguration = await service.GetRequiredClusterAsync("runtime", TestContext.Current.CancellationToken);

        Assert.Equal("runtime.example:9092", summary.Config.BootstrapServers);
        Assert.Equal(KafkaClusterOwnership.RuntimeOwned, summary.Ownership);
        Assert.Null(summary.Config.SaslUsername);
        Assert.Null(summary.Config.SaslPassword);
        Assert.DoesNotContain("private-kafka-user", JsonSerializer.Serialize(summaries), StringComparison.Ordinal);
        Assert.DoesNotContain("private-kafka-secret", JsonSerializer.Serialize(summaries), StringComparison.Ordinal);
        Assert.Equal(runtime.SaslUsername, privateConfiguration.SaslUsername);
        Assert.Equal(runtime.SaslPassword, privateConfiguration.SaslPassword);
        Assert.Equal(" private-kafka-secret ", runtime.SaslPassword);
        Assert.Equal(summary.Config.UpdatedAt,
            Assert.Single(await service.ListClustersAsync(TestContext.Current.CancellationToken)).Config.UpdatedAt);
    }

    [Fact]
    public async Task TestConnectionAsync_WhenSummaryIsRedacted_ShouldUseExactPrivateCredentialsForEveryBrokerOperation()
    {
        var runtime = Cluster("runtime", "runtime.example:9092");
        var admin = Substitute.For<IKafkaAdminProvider>();
        admin.TestConnectionAsync(Arg.Any<KafkaClusterConfig>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new KafkaConnectionTestResult { Brokers = [new KafkaBrokerInfo()] }));
        admin.ListTopicMetadataAsync(Arg.Any<KafkaClusterConfig>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<KafkaTopicSummary>>([new(), new()]));
        admin.ListConsumerGroupsAsync(Arg.Any<KafkaClusterConfig>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<KafkaConsumerGroupSummary>>([new()]));
        KafkaClusterConfig? probed = null;
        var service = new KafkaClusterService(admin,
            Options.Create(new ModuleKafkaManagementOption()),
            (configuration, _) =>
            {
                probed = configuration;
                return Task.FromResult(KafkaBootstrapEndpointProbeResult.Success("runtime.example:9092"));
            }, Runtime(runtime));

        var summary = await service.TestConnectionAsync("runtime", TestContext.Current.CancellationToken);

        Assert.True(summary.IsReachable);
        Assert.Equal(1, summary.BrokerCount);
        Assert.Equal(2, summary.TopicCount);
        Assert.Equal(1, summary.ConsumerGroupCount);
        Assert.True(summary.HasTopicInventory);
        Assert.True(summary.HasConsumerGroupInventory);
        Assert.Equal(runtime.SaslUsername, probed!.SaslUsername);
        Assert.Equal(runtime.SaslPassword, probed.SaslPassword);
        await admin.Received(1).TestConnectionAsync(Arg.Is<KafkaClusterConfig>(configuration =>
            configuration.SaslUsername == runtime.SaslUsername && configuration.SaslPassword == runtime.SaslPassword),
            Arg.Any<CancellationToken>());
        await admin.Received(1).ListTopicMetadataAsync(Arg.Is<KafkaClusterConfig>(configuration =>
            configuration.SaslUsername == runtime.SaslUsername && configuration.SaslPassword == runtime.SaslPassword),
            Arg.Any<CancellationToken>());
        await admin.Received(1).ListConsumerGroupsAsync(Arg.Is<KafkaClusterConfig>(configuration =>
            configuration.SaslUsername == runtime.SaslUsername && configuration.SaslPassword == runtime.SaslPassword),
            Arg.Any<CancellationToken>());
        Assert.Null(summary.Config.SaslUsername);
        Assert.Null(summary.Config.SaslPassword);
        Assert.DoesNotContain("private-kafka-secret", JsonSerializer.Serialize(summary), StringComparison.Ordinal);
        Assert.DoesNotContain("private-kafka-user", JsonSerializer.Serialize(summary), StringComparison.Ordinal);
    }

    private static KafkaClusterService CreateService(ModuleKafkaManagementOption options, KafkaClusterConfig? runtime = null)
        => new(Substitute.For<IKafkaAdminProvider>(), Options.Create(options),
            (_, _) => Task.FromResult(KafkaBootstrapEndpointProbeResult.Success("test")), runtime is null ? null : Runtime(runtime));

    private static IKafkaClusterConfigProvider Runtime(KafkaClusterConfig cluster)
    {
        var provider = Substitute.For<IKafkaClusterConfigProvider>();
        provider.GetCluster().Returns(cluster);
        return provider;
    }

    private static KafkaClusterConfig Cluster(string id, string bootstrapServers) => new()
    {
        ClusterId = id,
        DisplayName = id,
        BootstrapServers = bootstrapServers,
        SecurityProtocol = "SaslSsl",
        SaslMechanism = "Plain",
        SaslUsername = "private-kafka-user",
        SaslPassword = " private-kafka-secret "
    };
}
