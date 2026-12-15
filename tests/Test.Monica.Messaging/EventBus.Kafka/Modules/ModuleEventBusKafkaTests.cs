using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Localization;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.EventBus.Kafka.Modules;

/// <summary>
/// Verifies Kafka HTTP envelopes through host-owned composition without explicit result-envelope registration.
/// </summary>
public sealed class ModuleEventBusKafkaTests
{
    private const string EXTERNAL_CLUSTER_ID = "externally-managed/上海?revision=2026#inspection%25";

    [Theory]
    [InlineData("en-US", "Gets Kafka EventBus integration state")]
    [InlineData("zh-CN", "获取 Kafka EventBus 集成状态")]
    public async Task AddKafkaManagement_WhenLocalized_ShouldLoadEmbeddedResourceFromEventBusKafka(
        string cultureName, string expected)
    {
        await using var application = await new KafkaApiTestApplicationFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var originalCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(cultureName);
            var localizer = application.Services.GetRequiredService<IStringLocalizer<KafkaManagementResource>>();
            var summary = localizer["Api:Integration:Get:Summary"];
            Assert.False(summary.ResourceNotFound);
            Assert.Equal(expected, summary.Value);
            Assert.Equal(typeof(ModuleEventBusKafka).Assembly, typeof(KafkaManagementResource).Assembly);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [Fact]
    public async Task AddEventBusKafka_WhenHostsHaveDifferentVisibleClusters_ShouldProjectIsolatedIntegrationEnvelopes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var emptyApplication = await new KafkaApiTestApplicationFactory().CreateAsync(
            cancellationToken: cancellationToken);
        await using var externalApplication = await new KafkaApiTestApplicationFactory(includeExternalCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        using var emptyClient = CreateTestServerClient(emptyApplication);
        using var externalClient = CreateTestServerClient(externalApplication);

        using var emptyResponse = await emptyClient.GetAsync("/eventbus-kafka/integration", cancellationToken);
        using var externalResponse = await externalClient.GetAsync("/eventbus-kafka/integration", cancellationToken);

        emptyResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var emptyEnvelope = await ReadEnvelopeAsync<KafkaIntegrationSnapshot>(
            emptyApplication, emptyResponse, cancellationToken);
        emptyEnvelope.Status.Should().Be(ResultStatus.Ok);
        emptyEnvelope.Message.Should().BeNullOrEmpty();
        emptyEnvelope.Data.Should().NotBeNull();
        var emptySnapshot = emptyEnvelope.Data!;
        emptySnapshot.Mode.Should().Be(KafkaIntegrationMode.NotConfigured);
        emptySnapshot.PrimaryClusterId.Should().BeNull();
        emptySnapshot.Capabilities.Should().Be(KafkaConsoleCapabilities.None);

        externalResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var externalEnvelope = await ReadEnvelopeAsync<KafkaIntegrationSnapshot>(
            externalApplication, externalResponse, cancellationToken);
        externalEnvelope.Status.Should().Be(ResultStatus.Ok);
        externalEnvelope.Message.Should().BeNullOrEmpty();
        externalEnvelope.Data.Should().NotBeNull();
        var externalSnapshot = externalEnvelope.Data!;
        externalSnapshot.Mode.Should().Be(KafkaIntegrationMode.ManagementOnly);
        externalSnapshot.PrimaryClusterId.Should().Be(EXTERNAL_CLUSTER_ID);
        externalSnapshot.Capabilities.Should().Be(KafkaConsoleCapabilities.None);
    }

    [Fact]
    public async Task AddEventBusKafka_WhenTopicCredentialsAreExternal_ShouldProjectFailureEnvelopeBeforeBrokerAccess()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new KafkaApiTestApplicationFactory(includeExternalCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        using var client = CreateTestServerClient(application);

        using var response = await client.PostAsJsonAsync("/eventbus-kafka/topics/messages",
            new KafkaTopicMessagesRequest
            {
                ClusterId = EXTERNAL_CLUSTER_ID,
                TopicName = "module-test.preview",
                MaxMessages = 1
            }, cancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var envelope = await ReadEnvelopeAsync<KafkaTopicMessageBatch>(application, response, cancellationToken);
        envelope.Status.Should().Be(ResultStatus.BadRequest);
        envelope.Message.Should().NotBeNullOrWhiteSpace();
        envelope.Message.Should().Be("Failed to read Kafka topic messages");
        envelope.Data.Should().BeNull();
        var serializerOptions = application.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        envelope.TryGetError(serializerOptions, out var error).Should().BeTrue();
        error.Should().NotBeNull();
        var declaredError = error!;
        declaredError.Code.Should().Be(ResultErrorCodes.OperationFailed);
        declaredError.TraceId.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task UseKafkaProvider_WhenOnlyTheRuntimeClusterIsDeclared_ShouldReportNoOverride()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = await new KafkaApiTestApplicationFactory(includeRuntimeCluster: true)
            .CreateAsync(cancellationToken: cancellationToken);
        using var client = CreateTestServerClient(application);
        using var response = await client.GetAsync("/eventbus-kafka/clusters", cancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var envelope = await ReadEnvelopeAsync<KafkaClusterSummary[]>(application, response, cancellationToken);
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
        await using var app = await new KafkaApiTestApplicationFactory(includeRuntimeCluster: true, includeAlias: true)
            .CreateAsync(cancellationToken: token);
        using var client = CreateTestServerClient(app);
        var bindings = app.Services.GetRequiredService<KafkaRuntimeBindings>();
        var explicitRoute = new KafkaRuntimeBinding("runtime-kafka", "127.0.0.1:1", "Plaintext", "sync", "shared-group", "channel-1");
        using var stopped = bindings.Register(explicitRoute);
        using var replacement = bindings.Register(explicitRoute);
        using var ambiguous = bindings.Register(explicitRoute with { ClusterId = null, ChannelId = "ambiguous" });
        using var unique = bindings.Register(explicitRoute with { ClusterId = null, BootstrapServers = "other:2", ChannelId = "output", GroupId = null });
        stopped.Dispose();

        async Task<KafkaIntegrationSnapshot> Capture()
        {
            using var response = await client.GetAsync("/eventbus-kafka/integration", token);
            response.EnsureSuccessStatusCode();
            return (await ReadEnvelopeAsync<KafkaIntegrationSnapshot>(app, response, token)).Data!;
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

    private static HttpClient CreateTestServerClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private static async Task<Result<T>> ReadEnvelopeAsync<T>(
        MonicaTestApplication application,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var serializerOptions = application.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var envelope = JsonSerializer.Deserialize<Result<T>>(body, serializerOptions);
        envelope.Should().NotBeNull();
        return envelope!;
    }

    private sealed class KafkaApiTestApplicationFactory(bool includeExternalCluster = false, bool includeRuntimeCluster = false, bool includeAlias = false)
        : MonicaTestApplicationFactory<ModuleEventBusKafka>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(KafkaPermissions.Group).AllowAnonymous());
            builder.ConfigureModuleSystem(options =>
            {
                options.AutoAddMonicaHttpListener = false;
                options.EnableMinimalApiByDefault = false;
            });
            var management = builder.AddKafkaManagement(options => options.EnableMinimalApi = true);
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
