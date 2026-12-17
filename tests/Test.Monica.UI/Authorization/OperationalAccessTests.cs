using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.DependencyInjection.Facades;
using Monica.Core.DependencyInjection.Models;
using Monica.Core.Execution.Facades;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.ObservableInstance.Facades;
using Monica.Core.Results;
using Monica.Core.UI.UISystemInfo.Facades;
using Monica.DevOps.FileOps.Facades;
using Monica.DevOps.Git.Facades;
using Monica.DevOps.Git.Models;
using Monica.DevOps.K8S.Facades;
using Monica.DevOps.Terminal.Facades;
using Monica.JobScheduler.Seeder.Facades;
using Monica.Locker.Facades;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.UI.Logging.Support;
using Xunit;

namespace Test.Monica.UI.Authorization;

public sealed class OperationalAccessTests
{
    private const string DIAGNOSTICS_SERVICE_KEY = "operational-inspection-test";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Facades_WhenOnlyInspectionIsGranted_ShouldSeparateReadsFromCommands(bool inspect)
    {
        await using var app = await new Factory(inspect).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        await using var other = app.CreateScope(Token);
        var read = inspect ? ResultStatus.Ok : ResultStatus.Unauthorized;
        var files = scope.Resolve<FileOpsFacade>();
        Assert.NotSame(files, other.Resolve<FileOpsFacade>());
        Assert.Equal(read, (await files.GetRuntimeConfigAsync(Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await files.OpenDownloadAsync("missing", Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await files.CreateDirectoryAsync(new() { DirectoryName = "denied" }, Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await files.DeleteEntryAsync(new() { Path = "denied" }, Token)).Status);

        var git = scope.Resolve<GitFacade>();
        Assert.Equal(read, (await git.GetRepositoriesAsync()).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await git.GetCredentialsAsync()).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await git.SyncRepositoryAsync("missing")).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await git.DeleteRepositoryAsync("missing")).Status);
        var cluster = scope.Resolve<K8SFacade>();
        Assert.Equal(read, (await cluster.GetRuntimeConfigAsync(Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await cluster.RestartServiceAsync("namespace", "service", Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await scope.Resolve<TerminalFacade>().GetEnvironmentAsync()).Status);

        var seeders = scope.Resolve<SeederFacade>();
        Assert.NotSame(seeders, other.Resolve<SeederFacade>());
        Assert.Equal(read, (await seeders.GetSnapshotAsync(Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await seeders.RunAsync("missing", Token)).Status);
        var leases = scope.Resolve<LeaseDiagnosticsFacade>();
        Assert.Equal(read, (await leases.GetInventoryAsync(Token)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await leases.RevokeAsync("missing", new("test", "resource"), Token)).Status);
        var system = scope.Resolve<SystemInfoFacade>();
        Assert.NotSame(system, other.Resolve<SystemInfoFacade>());
        var snapshot = await system.GetSnapshotAsync();
        Assert.Equal(read, snapshot.Status);
        Assert.Null(snapshot.Data?.MonicaHost);
        if (inspect)
        {
            Assert.Empty(snapshot.Data!.Endpoints);
            Assert.Null(snapshot.Data.Process.ProcessId);
            Assert.Null(snapshot.Data.Host.MachineName);
        }
        Assert.Equal(ResultStatus.Unauthorized, (await system.GetSensitiveSnapshotAsync()).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await system.RequestSelfRestartAsync()).Status);

        var diagnostics = scope.Resolve<ModuleDiagnosticsFacade>();
        Assert.Equal(read, (await diagnostics.GetSnapshotAsync()).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await diagnostics.GetCatalogAsync(Token)).Status);
        var policies = await diagnostics.GetPermissionsAsync(Token);
        Assert.Equal(read, policies.Status);
        if (inspect)
        {
            Assert.Same(scope.Resolve<IPermissionCatalog>().Policies, policies.Data);
            Assert.Null(policies.Message);
        }
        else
        {
            Assert.Null(policies.Data);
            Assert.Equal("Authentication required.", policies.Message);
        }
        var registrations = await scope.Resolve<DependencyInjectionDiagnosticsFacade>().GetSnapshotAsync();
        Assert.Equal(read, registrations.Status);
        if (inspect)
        {
            Assert.NotNull(registrations.Data);
            var descriptor = Assert.Single(registrations.Data.Descriptors, entry => entry.ServiceKey == DIAGNOSTICS_SERVICE_KEY);
            Assert.True(descriptor.IsKeyedService);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
            Assert.Equal(DependencyInjectionDescriptorImplementationKind.Instance, descriptor.ImplementationKind);
        }
        else
        {
            Assert.Null(registrations.Data);
        }
        Assert.Equal(read, (await scope.Resolve<ExecutionPipelineCatalogFacade>().GetSnapshotAsync()).Status);
        var instances = scope.Resolve<ObservableInstanceFacade>();
        Assert.Equal(read, (await instances.GetAllInstancesAsync()).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await instances.ClearInstanceHistoryAsync("missing")).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Http_WhenInspectionChanges_ShouldEnforceContractsBeforeBindingOrInvoking(bool inspect)
    {
        await using var app = await new Factory(inspect).CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var webhook = Assert.Single(routes, route => route.RoutePattern.RawText == "/git/webhooks/{provider}");
        Assert.NotNull(webhook.Metadata.GetMetadata<OperationalAccessContract>());
        Assert.NotNull(webhook.Metadata.GetMetadata<IAllowAnonymous>());
        foreach (var endpoint in routes.Where(route => route.RoutePattern.RawText?.StartsWith("/file-ops/") == true
                     || route.RoutePattern.RawText?.StartsWith("/k8s/") == true))
        {
            Assert.NotNull(endpoint.Metadata.GetMetadata<OperationalAccessContract>());
            Assert.NotNull(endpoint.Metadata.GetMetadata<PermissionEndpointMetadata>());
        }

        foreach (var path in new[] { "/file-ops/runtime-config", "/k8s/runtime-config", "/system/info",
                     "/observable-instance-ui/instances", "/observable-instance-ui/statistics", "/xml-docs/cache", "/model-query/status", "/swagger/v1/swagger.json" })
        {
            using var response = await client.GetAsync(path, Token);
            Assert.True(response.StatusCode == (inspect ? HttpStatusCode.OK : HttpStatusCode.Unauthorized),
                $"{path} returned {response.StatusCode}.");
        }

        foreach (var path in new[] { "/system/info/sensitive", "/file-ops/download" })
        {
            using var response = await client.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        foreach (var path in new[] { "/file-ops/delete", "/file-ops/download/archive", "/xml-docs/cache/clear", "/system/restart" })
        {
            using var response = await client.PostAsync(path, null, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Logging_WhenRulesDiffer_ShouldAuthorizeListingAndBothDownloadsIndependently(bool view, bool download)
    {
        using var factory = new LoggingUITestApplicationFactory(enableMinimalApi: true, authorize: auth =>
        {
            if (view) auth.For(LoggingPermissions.View).AllowAnonymous();
            if (download) auth.For(LoggingPermissions.Download).AllowAnonymous();
        });
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText?.StartsWith("/logging-ui/") == true).ToArray();
        Assert.Equal(3, routes.Length);
        Assert.All(routes, route => Assert.NotNull(route.Metadata.GetMetadata<OperationalAccessContract>()));
        using var list = await client.GetAsync("/logging-ui/files", Token);
        Assert.Equal(view ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, list.StatusCode);
        using var export = await client.GetAsync("/logging-ui/current/export", Token);
        Assert.Equal(download ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, export.StatusCode);
        using var file = await client.GetAsync("/logging-ui/files/missing.log", Token);
        Assert.Equal(download ? HttpStatusCode.BadRequest : HttpStatusCode.Unauthorized, file.StatusCode);
    }

    private sealed class DiagnosticsService;

    private sealed class Factory(bool inspect) : MonicaTestApplicationFactory<OperationalAccessTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.ApplicationName = typeof(OperationalAccessTests).Assembly.GetName().Name!;
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddKeyedSingleton(DIAGNOSTICS_SERVICE_KEY, new DiagnosticsService());
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            builder.AddAuthorization(auth =>
            {
                if (inspect) auth.For(FileOpsPermissions.View, GitPermissions.View, K8SPermissions.View,
                    SystemInfoPermissions.View, SeederPermissions.View, LockerPermissions.View, ModuleSystemPermissions.View,
                    DependencyInjectionPermissions.View, ExecutionPipelinePermissions.View, ObservableInstancePermissions.View,
                    XmlDocumentationPermissions.View, SwaggerPermissions.View, ModelQueryPermissions.View).AllowAnonymous();
            });
            builder.AddFileOps(options => options.EnableMinimalApi = true);
            builder.AddGit(options => options.EnableMinimalApi = true).UseSyncTriggers(GitSyncTrigger.Manual);
            builder.AddK8S(options => options.EnableMinimalApi = true);
            builder.AddTerminal();
            builder.AddSeeder();
            builder.AddLeaseDiagnostics();
            builder.AddModuleSystem();
            builder.AddDependencyInjectionUI();
            builder.AddSystemInfoUI(options =>
            {
                options.EnableMinimalApi = true;
                options.EnableSelfRestartAction = true;
            });
            builder.AddObservableInstanceUI(options => options.EnableMinimalApi = true);
            builder.AddXmlDocumentation(options => options.EnableMinimalApi = true);
            builder.AddSwagger(options => options.DisableXmlDocumentation = true);
            builder.AddModelQueryHttp(options => options.EnableMinimalApi = true);
        }
    }
}
