using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.BuildingBlocks.Facades;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Facades;
using Monica.EventBus.UI.Facades;
using Monica.HealthCheck.Facades;
using Monica.Markdown.Facades;
using Monica.Modules;
using Monica.OpenTelemetry.InProcessCollector.Facades;
using Monica.Profiling.ExecutionTiming.Facades;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Repository.Facades;
using Monica.ServiceDiscovery.Facades;
using Monica.StateStore.UI.Facades;
using Monica.Testing.Hosting;
using Monica.UI.UIDiffHighlight.Facades;
using Monica.Utilities.UI.Connectivity.Facades;
using Monica.Utilities.UI.Text.Facades;
using Monica.Utilities.UI.Text.Models;
using Xunit;

namespace Test.Monica.UI.Authorization;

public sealed class OperationalModulePermissionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Facades_WithPublicInspection_ShouldExcludeSensitiveReadsAndCommands(bool inspect)
    {
        await using var app = await new Factory(inspect).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        await using var other = app.CreateScope(Token);
        var read = inspect ? ResultStatus.Ok : ResultStatus.Unauthorized;
        const ResultStatus denied = ResultStatus.Unauthorized;
        Assert.Equal(read, (await scope.Resolve<BuildingBlocksFacade>().GetAllAsync()).Status);
        Assert.Equal(read, (await scope.Resolve<MarkdownFacade>().GetAllDocumentGroupsAsync()).Status);
        Assert.Equal(read, (await scope.Resolve<ExecutionTimingFacade>().GetStatisticsAsync()).Status);
        Assert.Equal(read, (await scope.Resolve<HealthCheckFacade>().GetSnapshotAsync(cancellationToken: Token)).Status);
        Assert.Equal(read, (await scope.Resolve<RoleHealthFacade>().GetSnapshotAsync()).Status);
        Assert.Equal(read, (await scope.Resolve<DiffHighlightFacade>().HighlightAsync("old", "new")).Status);
        Assert.Equal(read, (await scope.Resolve<TextTransformFacade>().TransformAsync(new("{}", TextTransformOperation.FormatJson))).Status);
        Assert.Equal(denied, (await scope.Resolve<ConnectivityProbeFacade>().ProbeAsync(null!, Token)).Status);
        Assert.Equal(denied, (await scope.Resolve<MemoryDiagnosticsFacade>().GetCurrentSnapshotAsync()).Status);
        Assert.Equal(denied, (await scope.Resolve<OpenTelemetryFacade>().GetSnapshotAsync()).Status);

        var registry = scope.Resolve<ServiceDiscoveryFacade>();
        Assert.Equal(denied, (await registry.GetElectionConfigAsync()).Status);
        Assert.Equal(denied, (await registry.ReleaseLeaderAsync()).Status);
        Assert.Equal(denied, (await scope.Resolve<ServiceEndpointDiscoveryFacade>().RefreshAsync(Token)).Status);
        var store = scope.Resolve<StateStoreFacade>();
        Assert.NotSame(store, other.Resolve<StateStoreFacade>());
        Assert.Equal(denied, (await store.GetProviderSnapshotAsync()).Status);
        Assert.Equal(denied, (await store.CreateKeyAsync(null, null!, Token)).Status);
        Assert.Equal(denied, (await store.DeleteKeyAsync(null, "missing", cancellationToken: Token)).Status);
        var repository = scope.Resolve<RepositoryDiagnosticsFacade>();
        Assert.Equal(denied, (await repository.GetRegisteredContextsAsync(true, Token)).Status);
        Assert.Equal(denied, (await repository.UpdateMigrationAsync("missing", TimeSpan.FromSeconds(1), Token)).Status);

        var events = scope.Resolve<EventBusFacade>();
        Assert.NotSame(events, other.Resolve<EventBusFacade>());
        Assert.Equal(read, (await events.GetStatisticsAsync()).Status);
        Assert.Equal(denied, (await events.UnsubscribeAsync(default)).Status);
        var kafka = scope.Resolve<KafkaConsoleFacade>();
        Assert.Equal(denied, (await kafka.ListClustersAsync(Token)).Status);
        Assert.Equal(denied, (await kafka.DeleteClusterAsync("missing", Token)).Status);
        Assert.Equal(denied, (await kafka.ProbeBrokersAsync("missing", Token)).Status);
    }

    [Fact]
    public async Task Http_WithNoGrants_ShouldProtectOperationalRoutesAndKeepProbesAnonymous()
    {
        await using var app = await new Factory(false).CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        foreach (var path in new[] { "/alive", "/health" })
        {
            var probe = Assert.Single(routes, route => route.RoutePattern.RawText == path);
            Assert.NotNull(probe.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.Null(probe.Metadata.GetMetadata<OperationalAccessContract>());
            using var health = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        foreach (var path in new[] { "/framework/building-blocks", "/registry/election-config", "/eventbus-ui/subscriptions",
                     "/eventbus-kafka/integration", "/execution-timing/statistics", "/opentelemetry/snapshot", "/metrics" })
        {
            var route = Assert.Single(routes, e => e.RoutePattern.RawText == path);
            Assert.NotNull(route.Metadata.GetMetadata<OperationalAccessContract>());
            Assert.NotNull(route.Metadata.GetMetadata<PermissionEndpointMetadata>());
            using var response = await client.GetAsync(path, Token);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{path} returned {response.StatusCode}.");
        }
        using var diff = await client.PostAsync("/diff-highlight", null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, diff.StatusCode);
        var asset = Assert.Single(routes, e => e.RoutePattern.RawText?.StartsWith("/markdown-ui/assets/") == true);
        Assert.Equal(MarkdownPermissions.View, asset.Metadata.GetMetadata<PermissionEndpointMetadata>()?.Permission);
    }

    private sealed class Factory(bool inspect) : MonicaTestApplicationFactory<OperationalModulePermissionTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.ApplicationName = typeof(OperationalModulePermissionTests).Assembly.GetName().Name!;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            builder.AddAuthorization(auth =>
            {
                if (inspect) auth.ForOperational()
                    .Where(p => p.Effect == PermissionEffect.Read && p.Traits == PermissionTraits.None).AllowAnonymous();
            });
            builder.AddBuildingBlocks(options => options.EnableMinimalApi = true);
            builder.AddBuildingBlocksUI();
            builder.AddMarkdownUI(options => options.EnableMinimalApi = true);
            builder.AddServiceDiscovery(options => options.EnableMinimalApi = true).AsStandalone().UseMemoryStorage();
            builder.AddServiceDiscoveryUI();
            builder.AddStateStoreUI();
            builder.AddRepositoryUI();
            builder.AddEventBus(options => options.DisableAutoDiscovery = true).UseNoOpDistributedEventBus();
            builder.AddEventBusUI(options => options.EnableMinimalApi = true);
            builder.AddKafkaManagement(options => options.EnableMinimalApi = true).UseInMemoryStore();
            builder.AddEventBusKafkaUI();
            builder.AddHealthCheckUI();
            builder.AddOpenTelemetry(options => options.EnableMinimalApi = true).UseInProcessCollector().UsePrometheusEndpoint();
            builder.AddOpenTelemetryUI();
            builder.AddExecutionTiming(options => options.EnableMinimalApi = true);
            builder.AddExecutionTimingUI();
            builder.AddMemoryAnalysisUI();
            builder.AddDiffHighlightUI(options => options.EnableMinimalApi = true);
            builder.AddUtilitiesUI();
            builder.AddStackTraceUI();
        }
    }
}
