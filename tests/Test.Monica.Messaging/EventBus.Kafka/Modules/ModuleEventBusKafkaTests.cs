using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Bootstrap;
using Monica.Core.Configuration;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Configurations;
using Monica.EventBus.Kafka.Facades;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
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
    public async Task UseKafkaProvider_WhenOnlyTheRuntimeClusterIsDeclared_ShouldBeReadOnlyWithoutConfiguration()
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
        var facade = scope.Resolve<KafkaConsoleFacade>();
        Assert.False((await facade.GetIntegrationAsync(cancellationToken)).Data!.ClusterEditingEnabled);
        Assert.False((await facade.OpenClusterEditorAsync(null, cancellationToken)).IsSuccess());
        Assert.Null(application.Services.GetService<IOptionsEditor<OptionsKafkaClusters>>());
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

    [Fact]
    public async Task ManagedClusters_UseModuleDeclarationAndReviewRevisionWithoutOverridingHostConnections()
    {
        var root = Directory.CreateTempSubdirectory("kafka-settings-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            await using var app = await new KafkaManagementTestApplicationFactory(
                includeExternalCluster: true, includeRuntimeCluster: true, store: root.FullName).CreateAsync(cancellationToken: token);
            await using var scope = app.CreateScope(token);
            var facade = scope.Resolve<KafkaConsoleFacade>();
            var service = scope.Resolve<KafkaClusterService>();
            Assert.True((await facade.GetIntegrationAsync(token)).Data!.ClusterEditingEnabled);
            var create = (await facade.OpenClusterEditorAsync(null, token)).Data!;
            Assert.Equal("Monica.Kafka.Clusters", create.Revision.DefinitionKey);
            foreach (var id in new[] { EXTERNAL_CLUSTER_ID, "runtime-kafka" })
            {
                Assert.False((await facade.OpenClusterEditorAsync(id, token)).IsSuccess());
                Assert.False((await facade.UpsertClusterAsync(new(new KafkaClusterConfig
                    { ClusterId = id, BootstrapServers = "other:1" }, create.Revision, null), token)).IsSuccess());
                Assert.False((await facade.DeleteClusterAsync(id, create.Revision, token)).IsSuccess());
            }

            var cluster = new KafkaClusterConfig
            {
                ClusterId = "managed", BootstrapServers = "managed:9092",
                SaslUsername = "private-user", SaslPassword = " secret "
            };
            var saved = await facade.UpsertClusterAsync(new(cluster, create.Revision, null), token);
            Assert.True(saved.IsSuccess(), saved.Message);
            var summary = Assert.Single((await facade.ListClustersAsync(token)).Data!, c => c.Ownership == KafkaClusterOwnership.Managed);
            Assert.Null(summary.Config.SaslPassword);
            var draft = (await facade.OpenClusterEditorAsync("managed", token)).Data!;
            Assert.Null(draft.Cluster!.SaslUsername);
            Assert.Null(draft.Cluster.SaslPassword);
            draft.Cluster.DisplayName = "Edited";
            Assert.True((await facade.UpsertClusterAsync(new(draft.Cluster, draft.Revision, "managed"), token)).IsSuccess());
            var actual = await service.GetRequiredClusterAsync("managed", token);
            Assert.Equal("Edited", actual.DisplayName);
            Assert.Equal("private-user", actual.SaslUsername);
            Assert.Equal(" secret ", actual.SaslPassword);
            Assert.Equal(ResultStatus.Conflict, (await facade.DeleteClusterAsync("managed", draft.Revision, token)).Status);
            var latest = (await facade.OpenClusterEditorAsync("managed", token)).Data!;
            latest.Cluster!.SaslPassword = " new secret ";
            Assert.True((await facade.UpsertClusterAsync(new(latest.Cluster, latest.Revision, "managed"), token)).IsSuccess());
            Assert.Equal(" new secret ", (await service.GetRequiredClusterAsync("managed", token)).SaslPassword);
            var delete = (await facade.OpenClusterEditorAsync("managed", token)).Data!;
            Assert.True((await facade.DeleteClusterAsync("managed", delete.Revision, token)).IsSuccess());
            Assert.DoesNotContain((await facade.ListClustersAsync(token)).Data!, c => c.Ownership == KafkaClusterOwnership.Managed);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ClusterEditing_WhenHostSuppliesTheEditorAndOptions_ShouldWorkWithoutConfigurationModule()
    {
        var token = TestContext.Current.CancellationToken;
        var editor = Substitute.For<IOptionsEditor<OptionsKafkaClusters>>();
        var source = new OptionsKafkaClusters
        {
            KafkaClusterConfigs = [new() { ClusterId = "custom", BootstrapServers = "localhost:1" }]
        };
        var revision = new OptionsRevision("custom", "external", 12, null);
        editor.ReadAsync(token).Returns(new OptionsDocument<OptionsKafkaClusters>(source, revision, false));
        editor.UpdateAsync(revision, Arg.Any<Action<IOptionsEdit<OptionsKafkaClusters>>>(), Arg.Any<string>(), token)
            .Returns(new OptionsWriteResult(OptionsWriteStatus.Applied));
        await using var host = await new CustomEditorFactory(editor, source).CreateAsync(cancellationToken: token);
        await using var scope = host.CreateScope(token);
        var facade = scope.Resolve<KafkaConsoleFacade>();
        var cluster = Assert.Single((await facade.ListClustersAsync(token)).Data!);
        Assert.Equal("custom", cluster.Config.ClusterId);
        var draft = (await facade.OpenClusterEditorAsync("custom", token)).Data!;
        Assert.Equal(revision, draft.Revision);
        Assert.True((await facade.DeleteClusterAsync("custom", revision, token)).IsSuccess());
        await editor.Received(1).UpdateAsync(revision, Arg.Any<Action<IOptionsEdit<OptionsKafkaClusters>>>(), Arg.Any<string>(), token);
    }

    [Fact]
    public async Task ClusterEditing_WhenNoEditorWasProvided_ShouldReportTheMissingRegistrationAtStartup()
    {
        var error = await Record.ExceptionAsync(async () =>
        {
            await using var host = await new CustomEditorFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        });
        Assert.NotNull(error);
        Assert.Contains("IOptionsEditor", error.ToString(), StringComparison.Ordinal);
    }

    private sealed class CustomEditorFactory(IOptionsEditor<OptionsKafkaClusters>? editor = null, OptionsKafkaClusters? source = null)
        : MonicaTestApplicationFactory<ModuleEventBusKafka>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            if (editor is null) return;
            builder.Services.AddScoped(_ => editor);
            builder.Services.Configure<OptionsKafkaClusters>(options => options.KafkaClusterConfigs = source!.KafkaClusterConfigs);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(KafkaPermissions.Group).AllowAnonymous());
            builder.AddKafkaManagement(options => options.EnableClusterEditing = true);
        }
    }

    private sealed class KafkaManagementTestApplicationFactory(bool includeExternalCluster = false, bool includeRuntimeCluster = false, bool includeAlias = false, string? store = null)
        : MonicaTestApplicationFactory<ModuleEventBusKafka>
    {
        protected override Func<Type, bool> FilterDiscoveredType => _ => false;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth =>
            {
                auth.ForGroup(KafkaPermissions.Group).AllowAnonymous();
                if (store is not null) auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous();
            });
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            var management = builder.AddKafkaManagement(options => options.EnableClusterEditing = store is not null);
            if (store is not null)
                builder.AddConfiguration(MonicaConfigurationInputPlan.Create(plan =>
                    plan.UseFileConfigurationStore(options => options.RootDirectory = store)));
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
