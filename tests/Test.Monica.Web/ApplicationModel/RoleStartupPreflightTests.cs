using System.ComponentModel.DataAnnotations;
using System.Reflection;
using ApplicationModel.Domain;
using ApplicationModel.Role;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.HostedService.Models;
using Monica.ApplicationModel.Models;
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Results;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.ApplicationModel;

public sealed class RoleStartupPreflightTests
{
    private sealed record HostRoleRegistration(string RoleId);

    private const string WORKER_ROLE = "ordering.worker";
    private const string API_ROLE = "ordering.api";

    [Fact]
    public async Task ResourceHealth_ReportsOnlyOwnedCurrentFactsWithoutChangingPlacementOrInvocation()
    {
        var source = new Resources();
        await using var app = await new Factory(configure: services => services.AddSingleton<IRuntimeResourceSource>(source))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = app.Services.GetRequiredService<IRoleHealthStateProvider>();
        var snapshot = provider.GetSnapshot();
        Assert.Equal(2, snapshot.ApplicationCount);
        Assert.Equal("local-uat", snapshot.DeploymentScope);
        Assert.Equal([API_ROLE, WORKER_ROLE], app.Services.GetServices<HostRoleRegistration>().Select(item => item.RoleId).Order());
        Assert.Equal(RoleHealthStatus.Unobserved, snapshot.Roles.Single(role => role.RoleId == API_ROLE).Status);
        var worker = snapshot.Roles.Single(role => role.RoleId == WORKER_ROLE);
        Assert.Equal(RoleHealthStatus.Unhealthy, worker.Status);
        Assert.Equal(2, worker.ResourceCount);
        Assert.Equal(1, worker.ObservedCount);
        var activation = app.Services.GetRequiredService<ITypeActivationPolicy>();
        Assert.Equal([API_ROLE, WORKER_ROLE], activation.ActiveWorkloadOwners);
        Assert.Equal(ActivationMode.Automatic, activation.GetActivation(typeof(object), TypeActivationKind.Job, typeof(Worker)));
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        Assert.Equal("required", (await scope.Resolve<IWorkerQueryApi>().RequiredAsync(new(), scope.CancellationToken)).Data);
        source.Health = RuntimeResourceHealth.Healthy;
        Assert.Equal(RoleHealthStatus.Healthy, provider.GetSnapshot().Roles.Single(role => role.RoleId == WORKER_ROLE).Status);
    }

    private sealed class Resources : IRuntimeResourceSource
    {
        public RuntimeResourceHealth Health = RuntimeResourceHealth.Unhealthy;
        public IEnumerable<RuntimeResource> GetResources() =>
        [
            new("worker", "worker", "Worker", typeof(Worker), null, WORKER_ROLE, "worker", Health, default, default),
            new("unknown", "unknown", "Unknown", typeof(Worker), null, WORKER_ROLE, "unknown", RuntimeResourceHealth.Unknown, default, default),
            new("host", "host", "Host", typeof(object), null, null, "host", RuntimeResourceHealth.Unhealthy, default, default)
        ];
    }

    [Fact]
    public async Task RepeatedEarlyHostReads_ShareTheValidatedInstanceWithPreflightAndDi()
    {
        var factory = new Factory(earlySharedRead: true);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var actual = app.Services.GetRequiredService<IOptions<SharedStartupOptions>>().Value;
        Assert.Same(factory.FirstRead, actual);
        Assert.Same(factory.SecondRead, actual);
        Assert.Equal(1, actual.ValidationCalls);
    }

    [Fact]
    public async Task ScopedEarlyRead_RequiresPlacementBeforeReturningAnInstance()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() =>
            new Factory(earlyScopedRead: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("requires application-model preflight", error.ToString());
    }

    [Fact]
    public async Task InactiveWorkerInputs_RemainUnboundAndUnenforcedOnApiHost()
    {
        await using var app = await new Factory(combined: false, appId: "api", validWorker: false).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot().Roles.Single(entry => entry.RoleId == WORKER_ROLE);
        Assert.Equal(RoleHealthStatus.Inactive, role.Status);
        var options = app.Services.GetRequiredService<IOptions<WorkerStartupOptions>>();
        var unavailable = Assert.Throws<StartupConfigurationUnavailableException>(() => options.Value);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, unavailable.Status);
        using var appFacadeScope = app.Services.CreateScope();
        var result = await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>().GetDefinitionStateAsync(WorkerStartupOptions.KEY, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, result.Data?.StartupStatus);
        Assert.False(result.Data?.StartupCandidate?.RequiresRestart);
        Assert.Empty(result.Data!.StartupCandidate!.ValidationReport.Issues);
    }

    [Fact]
    public async Task EmptyApplication_PublishesInactiveRolesAndLeavesScopedDefinitionsUnbound()
    {
        await using var app = await new Factory(combined: true, appId: "api")
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var snapshot = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot();
        Assert.All(snapshot.Roles, role => Assert.Equal(RoleHealthStatus.Inactive, role.Status));
        Assert.Empty(app.Services.GetRequiredService<ITypeActivationPolicy>().ActiveWorkloadOwners!);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, Assert.Throws<StartupConfigurationUnavailableException>(
            () => app.Services.GetRequiredService<IOptions<WorkerStartupOptions>>().Value).Status);
    }

    [Fact]
    public async Task InvalidConfiguration_PreservesValidatorMessagesAndLogicalPaths()
    {
        var error = await Assert.ThrowsAsync<ConfigurationRuntimeValidationException>(() =>
            new Factory(unsafeValidator: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        var issue = Assert.Single(error.Report.Issues, finding => finding.DefinitionKey == "test.nested-startup");
        Assert.Equal(ConfigurationValidationIssueCode.ObjectRule, issue.Code);
        Assert.Equal(LogicalPath.Root.Append(new PropertySegment("Values")).Append(new DictionaryKeySegment("private-key"))
            .Append(new PropertySegment("Value")), issue.LogicalPath);
        Assert.Equal("Unexpected input private-input", issue.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidRequiredInput_BlocksStartupWheneverAssigned(bool combined)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new Factory(combined: combined, validWorker: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("worker-startup", error.ToString());
    }

    [Fact]
    public async Task UnscopedDefinition_AggregatesOtherStartupFailures()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new Factory(invalidShared: true, validWorker: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("worker-startup", error.ToString());
        Assert.Contains("shared-startup", error.ToString());
    }

    [Fact]
    public async Task OwnedStartupHookFailure_PreventsStartup()
    {
        var factory = new Factory(configure: services => services.AddHostedService<FailingStartupService>());
        var error = await Assert.ThrowsAnyAsync<Exception>(() => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("startup diagnostic fixture", error.ToString());
    }

    [Fact]
    public async Task BackgroundExit_ReportsUnhealthyWithoutClosingOtherOperations()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory(validWorker: true, configure: services =>
            services.AddHostedService<FailingBackgroundService>()).CreateAsync(cancellationToken: token);
        var service = app.Services.GetServices<IHostedService>().OfType<FailingBackgroundService>().Single();
        service.Exit.SetResult();
        await service.ExecuteTask!.WaitAsync(token);
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot().Roles.Single(r => r.RoleId == API_ROLE);
        Assert.Equal(RoleHealthStatus.Unhealthy, role.Status);
        Assert.Equal(HostedServiceState.Faulted, service.RuntimeInfo.CurrentState);
        await using var scope = app.CreateScope(token);
        Assert.Equal("api", (await scope.Resolve<IOrderingQueryApi>().ReadAsync(new(), token)).Data);
    }

    [Fact]
    public async Task StopAsync_WhenTheStoppingHookCancelsWork_ShouldReportStopped()
    {
        var token = TestContext.Current.CancellationToken;
        await using var app = await new Factory(validWorker: true, configure: services =>
            services.AddHostedService<FailingBackgroundService>()).CreateAsync(cancellationToken: token);
        var service = app.Services.GetServices<IHostedService>().OfType<FailingBackgroundService>().Single();

        await service.StopAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);

        Assert.Equal(HostedServiceState.Stopped, service.RuntimeInfo.CurrentState);
    }

    private sealed class Factory(bool combined = true,
        string appId = "worker", bool invalidShared = false, bool unsafeValidator = false, bool earlySharedRead = false,
        bool earlyScopedRead = false, bool validWorker = true, Action<IServiceCollection>? configure = null)
        : MonicaTestApplicationFactory<ApiQuery>
    {
        internal SharedStartupOptions? FirstRead { get; private set; }
        internal SharedStartupOptions? SecondRead { get; private set; }

        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApiQuery).Assembly, typeof(DomainDeclaration).Assembly, typeof(Worker).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            var input = new Dictionary<string, string?>
            {
                ["WorkerStartup:Attempts"] = validWorker ? "1" : "0",
                ["SharedStartup:Count"] = invalidShared ? "0" : "1",
            };
            if (unsafeValidator) input["NestedStartup:Values:private-key:Value"] = "private-input";
            builder.Configuration.AddInMemoryCollection(input);
            configure?.Invoke(builder.Services);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
            builder.ConfigureApplication(options =>
            {
                options.AppId = appId;
                options.DeploymentScope = "local-uat";
            });
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = typeof(ScenarioManifest);
                options.ConfigureActiveRole = (roleId, context) => context.Services.AddSingleton(new HostRoleRegistration(roleId));
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["worker"] = new() { Roles = combined ? [API_ROLE, WORKER_ROLE] : [WORKER_ROLE] },
                    ["api"] = new() { Roles = combined ? [] : [API_ROLE] }
                };
            });
            builder.AddConfiguration();
            if (earlySharedRead)
            {
                FirstRead = builder.GetStartupOptions<SharedStartupOptions>();
                SecondRead = builder.GetStartupOptions<SharedStartupOptions>();
            }
            if (earlyScopedRead) builder.GetStartupOptions<WorkerStartupOptions>();
            if (configure is not null) builder.AddHostedService();
            builder.AddTestRouting();
        }
    }
}
