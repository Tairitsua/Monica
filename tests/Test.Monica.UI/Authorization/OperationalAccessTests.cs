using System.Net;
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
using Monica.Core.UI.SystemInfo.Facades;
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
        Assert.Equal(read, (await instances.CaptureAsync(TestContext.Current.CancellationToken)).Status);
        Assert.Equal(ResultStatus.Unauthorized, (await instances.ClearInstanceHistoryAsync(new("missing", "old"), TestContext.Current.CancellationToken)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Http_WhenInspectionChanges_ShouldEnforceContractsBeforeBindingOrInvoking(bool inspect)
    {
        await using var app = await new Factory(inspect).CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        Assert.DoesNotContain(routes, route => route.RoutePattern.RawText == "/git/webhooks/{provider}");
        foreach (var prefix in new[] { "/file-ops/", "/k8s/", "/system/", "/observable-instance-ui/", "/xml-docs/" })
        {
            Assert.DoesNotContain(routes, route => route.RoutePattern.RawText?.StartsWith(prefix, StringComparison.Ordinal) == true);
        }

        foreach (var path in new[] { "/model-query/status", "/swagger/v1/swagger.json" })
        {
            using var response = await client.GetAsync(path, Token);
            Assert.True(response.StatusCode == (inspect ? HttpStatusCode.OK : HttpStatusCode.Unauthorized),
                $"{path} returned {response.StatusCode}.");
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Logging_WhenRulesDiffer_ShouldAuthorizeDownloadsIndependentlyOfView(bool view, bool download)
    {
        using var factory = new LoggingUITestApplicationFactory(authorize: auth =>
        {
            if (view) auth.For(LoggingPermissions.View).AllowAnonymous();
            if (download) auth.For(LoggingPermissions.Download).AllowAnonymous();
        });
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText?.StartsWith("/logging-ui/") == true).ToArray();
        var route = Assert.Single(routes);
        Assert.Equal("/logging-ui/files/{*filePath}", route.RoutePattern.RawText);
        Assert.NotNull(route.Metadata.GetMetadata<OperationalAccessContract>());
        await File.WriteAllTextAsync(Path.Combine(factory.LogDirectory, "access.log"), "sensitive\n", Token);
        using var file = await client.GetAsync("/logging-ui/files/access.log", Token);
        Assert.Equal(download ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, file.StatusCode);
        Assert.Equal(download, file.Content.Headers.ContentDisposition is not null);
    }

    [Fact]
    public async Task SwaggerDocument_WhenRequestUsesAnotherPort_ShouldReturnNotFound()
    {
        await using var app = await new Factory(true, 31447).CreateAsync(cancellationToken: Token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json", Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed class DiagnosticsService;

    private sealed class Factory(bool inspect, int? endpointPort = null) : MonicaTestApplicationFactory<OperationalAccessTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.ApplicationName = typeof(OperationalAccessTests).Assembly.GetName().Name!;
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddKeyedSingleton(DIAGNOSTICS_SERVICE_KEY, new DiagnosticsService());
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureModuleSystem(options =>
            {
                options.AutoAddMonicaHttpListener = false;
                options.MonicaEndpointPort = endpointPort;
            });
            builder.ConfigureTypeDiscovery(discovery => discovery.ExcludeDefault());
            builder.AddAuthorization(auth =>
            {
                if (inspect) auth.For(FileOpsPermissions.View, GitPermissions.View, K8SPermissions.View,
                    SystemInfoPermissions.View, SeederPermissions.View, LockerPermissions.View, ModuleSystemPermissions.View,
                    DependencyInjectionPermissions.View, ExecutionPipelinePermissions.View, ObservableInstancePermissions.View,
                    SwaggerPermissions.View, ModelQueryPermissions.View).AllowAnonymous();
            });
            builder.AddFileOps();
            builder.AddGit().UseSyncTriggers(GitSyncTrigger.Manual);
            builder.AddK8S();
            builder.AddTerminal();
            builder.AddSeeder();
            builder.AddLeaseDiagnostics();
            builder.AddModuleSystem();
            builder.AddDependencyInjectionUI();
            builder.AddSystemInfoUI(options =>
            {
                options.EnableSelfRestartAction = true;
            });
            builder.AddObservableInstanceUI();
            builder.AddXmlDocumentation();
            builder.AddSwagger(options => options.DisableXmlDocumentation = true);
            builder.AddModelQuery().UseStatusEndpoint();
        }
    }
}
