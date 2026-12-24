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
using Monica.OpenTelemetry.UI.State;
using Monica.Profiling.ExecutionTiming.Abstractions;
using Monica.Profiling.UI.ExecutionTiming.State;
using Monica.Profiling.ExecutionTiming.Facades;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Repository.Facades;
using Monica.ServiceDiscovery.Facades;
using Monica.StateStore.UI.Facades;
using Monica.Testing.Hosting;
using Monica.UI.Diff;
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
        Assert.IsType<DiffResult.Completed>(await scope.Resolve<IDiffHighlight>().HighlightAsync("old", "new", cancellationToken: Token));
        Assert.Equal(inspect, (await scope.Resolve<IPermissionAuthorizer>().AuthorizeAsync(DiffHighlightPermissions.View, ct: Token)).IsAllowed);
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
        Assert.Equal(denied, (await kafka.DeleteClusterAsync("missing", new("key", "source", 0, null), Token)).Status);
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

        foreach (var path in new[] { "/framework/building-blocks", "/registry/election-config", "/registry/release-leader",
                     "/eventbus-ui/subscriptions", "/eventbus-kafka/integration", "/execution-timing/statistics",
                     "/opentelemetry/snapshot", "/metrics", "/diff-highlight" })
        {
            Assert.DoesNotContain(routes, route => route.RoutePattern.RawText == path);
        }

        foreach (var path in new[] { "/framework/enum", "/registry/leader-status", "/registry/services" })
        {
            var route = Assert.Single(routes, e => e.RoutePattern.RawText == path);
            Assert.NotNull(route.Metadata.GetMetadata<OperationalAccessContract>());
            Assert.NotNull(route.Metadata.GetMetadata<PermissionEndpointMetadata>());
            using var response = await client.GetAsync(path, Token);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{path} returned {response.StatusCode}.");
        }
        var asset = Assert.Single(routes, e => e.RoutePattern.RawText?.StartsWith("/markdown-ui/assets/") == true);
        Assert.Equal(MarkdownPermissions.View, asset.Metadata.GetMetadata<PermissionEndpointMetadata>()?.Permission);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dashboards_WithoutExplicitCollection_ShouldKeepPermissionsAndLeaveRuntimeDisabled(bool sdk)
    {
        await using var app = await new PassiveDashboardFactory(sdk).CreateAsync(cancellationToken: Token);
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        Assert.Null(services.GetService<IExecutionTimingQuery>());
        Assert.Null(services.GetService<ExecutionTimingFacade>());
        Assert.Null(services.GetService<ExecutionTimingPageStateFactory>());
        Assert.Null(services.GetService<OpenTelemetryFacade>());
        Assert.Null(services.GetService<OpenTelemetryDashboardPageStateFactory>());
        var permissions = services.GetRequiredService<IPermissionAuthorizer>();
        Assert.False((await permissions.AuthorizeAsync(OpenTelemetryPermissions.View, ct: Token)).IsAllowed);
        Assert.True((await permissions.AuthorizeAsync(ExecutionTimingPermissions.View, ct: Token)).IsAllowed);
    }

    private sealed class PassiveDashboardFactory(bool sdk) : MonicaTestApplicationFactory<OperationalModulePermissionTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) =>
            builder.Environment.ApplicationName = typeof(OperationalModulePermissionTests).Assembly.GetName().Name!;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            builder.AddAuthorization(auth => auth.ForOperational()
                .Where(p => p.Effect == PermissionEffect.Read && p.Traits == PermissionTraits.None).AllowAnonymous());
            builder.AddOpenTelemetryUI();
            builder.AddExecutionTimingUI();
            if (sdk) builder.AddOpenTelemetry();
        }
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
            builder.AddBuildingBlocks().UseManagementApi();
            builder.AddBuildingBlocksUI();
            builder.AddMarkdownUI();
            builder.AddServiceDiscovery().UseManagementApi().AsStandalone().UseMemoryStorage();
            builder.AddServiceDiscoveryUI();
            builder.AddStateStoreUI();
            builder.AddRepositoryUI();
            builder.AddEventBus(options => options.DisableAutoDiscovery = true).UseNoOpDistributedEventBus();
            builder.AddEventBusUI();
            builder.AddKafkaManagement();
            builder.AddKafkaUI();
            builder.AddHealthCheckUI();
            builder.AddOpenTelemetry().UseInProcessCollector();
            builder.AddOpenTelemetryUI();
            builder.AddExecutionTiming();
            builder.AddExecutionTimingUI();
            builder.AddMemoryDiagnosticsUI();
            builder.AddDiffHighlightUI();
            builder.AddUtilitiesUI();
            builder.AddStackTraceUI();
        }
    }
}
