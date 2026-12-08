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
using Monica.Core.HostedService.Abstractions;
using Monica.Core.ObservableInstance.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Mediator;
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
    public async Task OptionalWorkerFault_QuarantinesAllOwnedBoundariesAndKeepsTheActualValueUnavailable()
    {
        await using var app = await new Factory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var roles = app.Services.GetRequiredService<IRoleHealthStateProvider>();
        var snapshot = roles.GetSnapshot();
        Assert.Equal([API_ROLE], app.Services.GetServices<HostRoleRegistration>().Select(registration => registration.RoleId));
        Assert.Equal(2, snapshot.ApplicationCount);
        Assert.Equal("local-uat", snapshot.DeploymentScope);
        Assert.Equal(RoleHealthStatus.Healthy, snapshot.Roles.Single(role => role.RoleId == API_ROLE).Status);
        var worker = snapshot.Roles.Single(role => role.RoleId == WORKER_ROLE);
        Assert.Equal(RoleHealthStatus.Faulted, worker.Status);
        Assert.Equal(RoleCriticality.Optional, worker.EffectiveCriticality);
        var issue = Assert.Single(Assert.Single(worker.Faults).ConfigurationIssues);
        Assert.Equal(WorkerStartupOptions.KEY, issue.DefinitionKey);
        var validation = app.Services.GetRequiredService<IConfigurationRuntimeValidationService>();
        Assert.False(validation.GetReport().IsValid);
        Assert.True(validation.GetEnforcementReport().IsValid);
        Assert.Null(issue.CandidateObservedValidInThisInstance);
        Assert.False(roles.GetSnapshot(true).Roles.Single(role => role.RoleId == WORKER_ROLE)
            .Faults.Single().ConfigurationIssues.Single().CandidateObservedValidInThisInstance);

        var activation = app.Services.GetRequiredService<ITypeActivationPolicy>();
        Assert.Equal([API_ROLE], activation.ActiveWorkloadOwners);
        Assert.Equal([WORKER_ROLE], activation.SuspendedWorkloadOwners);
        TypeActivationKind[] held = [TypeActivationKind.Job, TypeActivationKind.ExternalSubscription,
            TypeActivationKind.HostedService, TypeActivationKind.DataChannel, TypeActivationKind.Seeder, TypeActivationKind.Outbox];
        foreach (var boundary in held)
            Assert.Equal(ActivationMode.Disabled, activation.GetActivation(typeof(object), boundary, typeof(Worker)));
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var mediator = scope.Resolve<IMediator>();
        Assert.Equal("api", await mediator.Send(new ApiQuery(), scope.CancellationToken));
        var refusal = await Assert.ThrowsAsync<RoleUnavailableException>(() => mediator.Send(new OrdinaryQuery(), scope.CancellationToken));
        Assert.Equal(WORKER_ROLE, refusal.RoleId);
        var localOnly = await Assert.ThrowsAsync<RoleUnavailableException>(() => mediator.Send(new PrivateWorkerQuery(), scope.CancellationToken));
        Assert.Equal(WORKER_ROLE, localOnly.RoleId);

        app.Services.GetRequiredService<IConfiguration>()["WorkerStartup:Attempts"] = "4";
        var repairedCandidate = roles.GetSnapshot(true).Roles.Single(role => role.RoleId == WORKER_ROLE);
        Assert.Equal(RoleHealthStatus.Faulted, repairedCandidate.Status);
        Assert.True(repairedCandidate.Faults.Single().ConfigurationIssues.Single().CandidateObservedValidInThisInstance);
        Assert.Throws<StartupConfigurationUnavailableException>(() => app.Services.GetRequiredService<IOptions<WorkerStartupOptions>>().Value);
        var result = await app.Services.GetRequiredService<ConfigurationFacade>().GetDefinitionStateAsync(WorkerStartupOptions.KEY);
        Assert.NotNull(result.Data);
        Assert.Equal(ConfigurationStartupStatus.Faulted, result.Data.StartupStatus);
        var attempts = Assert.Single(result.Data.EffectiveValues);
        Assert.Null(attempts.DisplayValue);
        Assert.Null(attempts.EffectiveSource);
        Assert.Equal("4", attempts.StartupCandidate?.DisplayValue);
        Assert.True(attempts.StartupCandidate?.RequiresRestart);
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
    public async Task ReadinessChecks_TrackDegradationAndRecoveryIndependentlyOfStartupFaults()
    {
        await using var app = await new Factory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sink = app.Services.GetRequiredService<IRoleProbeStateSink>();
        var roles = app.Services.GetRequiredService<IRoleHealthStateProvider>();
        RoleHealthStatus Status(string id) => roles.GetSnapshot().Roles.Single(role => role.RoleId == id).Status;

        sink.Report(API_ROLE, "database", true);
        sink.Report(API_ROLE, "index", true);
        Assert.Equal(RoleHealthStatus.Degraded, Status(API_ROLE));
        sink.Report(API_ROLE, "database", false);
        Assert.Equal(RoleHealthStatus.Degraded, Status(API_ROLE));
        sink.Report(API_ROLE, "index", false);
        Assert.Equal(RoleHealthStatus.Healthy, Status(API_ROLE));
        sink.Report(WORKER_ROLE, "index", false);
        Assert.Equal(RoleHealthStatus.Faulted, Status(WORKER_ROLE));
    }

    [Fact]
    public async Task InactiveWorkerInputs_RemainUnboundAndUnenforcedOnApiHost()
    {
        await using var app = await new Factory(combined: false, appId: "api").CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot().Roles.Single(entry => entry.RoleId == WORKER_ROLE);
        Assert.Equal(RoleHealthStatus.Inactive, role.Status);
        Assert.Empty(role.Faults);
        var options = app.Services.GetRequiredService<IOptions<WorkerStartupOptions>>();
        var unavailable = Assert.Throws<StartupConfigurationUnavailableException>(() => options.Value);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, unavailable.Status);
        var result = await app.Services.GetRequiredService<ConfigurationFacade>().GetDefinitionStateAsync(WorkerStartupOptions.KEY);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, result.Data?.StartupStatus);
        Assert.False(result.Data?.StartupCandidate?.RequiresRestart);
        Assert.Equal(ConfigurationValidationCoverage.NotApplicable, result.Data?.StartupCandidate?.ValidationReport.Coverage);
    }

    [Fact]
    public async Task EmptyApplication_PublishesInactiveRolesAndLeavesScopedDefinitionsUnbound()
    {
        await using var app = await new Factory(combined: true, appId: "api")
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var snapshot = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot(true);
        Assert.All(snapshot.Roles, role => Assert.Equal(RoleHealthStatus.Inactive, role.Status));
        Assert.Empty(app.Services.GetRequiredService<ITypeActivationPolicy>().ActiveWorkloadOwners!);
        Assert.Equal(ConfigurationStartupStatus.NotRequiredOnHost, Assert.Throws<StartupConfigurationUnavailableException>(
            () => app.Services.GetRequiredService<IOptions<WorkerStartupOptions>>().Value).Status);
    }

    [Fact]
    public async Task RoleFaults_ExcludeValidatorMessagesAndDictionaryKeysFromDiagnosticEvidence()
    {
        await using var app = await new Factory(unsafeValidator: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot(true).Roles.Single(entry => entry.RoleId == WORKER_ROLE);
        var diagnostic = Assert.Single(role.Faults.SelectMany(fault => fault.ConfigurationIssues),
            issue => issue.DefinitionKey == "test.nested-startup");
        Assert.DoesNotContain("private-key", diagnostic.LogicalPath);
        Assert.DoesNotContain("private-input", diagnostic.Problem);
        var report = app.Services.GetRequiredService<IConfigurationRuntimeValidationService>().GetReport("test.nested-startup");
        var issue = Assert.Single(report.Issues);
        Assert.DoesNotContain("private-key", issue.LogicalPath.ToCanonicalString());
        Assert.DoesNotContain("private-input", issue.Problem);
    }

    [Theory]
    [InlineData("Auto", "Required", true)]
    [InlineData("Auto", "Optional", false)]
    [InlineData("FailFast", "Optional", true)]
    public async Task FatalPolicy_BlocksHostBeforeStartup(string mode, string criticality, bool combined)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new Factory(mode, criticality, combined)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("worker-startup", error.ToString());
    }

    [Fact]
    public async Task UnscopedDefinition_FailsEvenWithIsolateAllAndAggregatesOtherStartupFailures()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new Factory("IsolateAll", invalidShared: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("worker-startup", error.ToString());
        Assert.Contains("shared-startup", error.ToString());
    }

    [Fact]
    public async Task IsolateAll_AllowsDiagnosticsOnASingleFaultedRequiredRole()
    {
        await using var app = await new Factory("IsolateAll", "Required", false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(app.Services.GetRequiredService<IRoleHealthStateProvider>().IsRoleFaulted(WORKER_ROLE));
        Assert.Empty(app.Services.GetRequiredService<ITypeActivationPolicy>().ActiveWorkloadOwners!);
    }

    [Fact]
    public async Task RuntimeQuarantine_ClosesHandlerAdmissionBeforeParticipantsDrain()
    {
        var token = TestContext.Current.CancellationToken;
        var drain = new DrainParticipant();
        await using var app = await new Factory(validWorker: true, configure: services =>
            services.AddSingleton<IRoleLifecycleParticipant>(drain)).CreateAsync(cancellationToken: token);
        var coordinator = app.Services.GetRequiredService<IRoleFaultCoordinator>();
        var health = app.Services.GetRequiredService<IRoleHealthStateProvider>();
        var fault = RoleFaultRecord.ForResource(RoleFaultStage.RuntimeResource, typeof(Worker));
        await coordinator.ReportRuntimeResourceFaultAsync(WORKER_ROLE, false, fault, token);
        Assert.Equal(RoleHealthStatus.Degraded, health.GetSnapshot().Roles.Single(role => role.RoleId == WORKER_ROLE).Status);
        await using var scope = app.CreateScope(token);
        var mediator = scope.Resolve<IMediator>();
        Assert.Equal("required", await mediator.Send(new RoleQuery(), token));

        coordinator.ReportRuntimeResourceFault(WORKER_ROLE, true, fault);
        Assert.True(health.IsRoleFaulted(WORKER_ROLE));
        var quarantine = coordinator.ReportRuntimeResourceFaultAsync(WORKER_ROLE, true, fault, token);
        try
        {
            await drain.Entered.Task.WaitAsync(token);
            Assert.False(quarantine.IsCompleted);
            var policy = app.Services.GetRequiredService<ITypeActivationPolicy>();
            Assert.Contains(WORKER_ROLE, policy.SuspendedWorkloadOwners);
            Assert.DoesNotContain(WORKER_ROLE, policy.ActiveWorkloadOwners!);
            await Assert.ThrowsAsync<RoleUnavailableException>(() => mediator.Send(new PrivateWorkerQuery(), token));
            Assert.False(health.IsRoleFaulted(API_ROLE));
        }
        finally { drain.Release.TrySetResult(); }
        await quarantine;
        await coordinator.ReportRuntimeResourceFaultAsync(WORKER_ROLE, false, fault, token);
        Assert.Equal(RoleHealthStatus.Faulted, health.GetSnapshot().Roles.Single(role => role.RoleId == WORKER_ROLE).Status);
        Assert.Equal(1, drain.Calls);
    }

    [Theory]
    [InlineData("Auto", false)]
    [InlineData("IsolateAll", true)]
    public async Task OwnedStartupFailure_UsesRolePolicyEvenWhenHostedFailFastIsDisabled(string mode, bool isolate)
    {
        var drain = new DrainParticipant();
        var factory = new Factory(mode, validWorker: true, configure: services =>
        {
            services.AddSingleton<IRoleLifecycleParticipant>(drain);
            services.AddHostedService<FailingStartupService>();
        });
        var token = TestContext.Current.CancellationToken;
        if (!isolate)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => factory.CreateAsync(cancellationToken: token));
            Assert.Contains("startup diagnostic fixture", error.ToString());
            return;
        }

        await using var app = await factory.CreateAsync(cancellationToken: token);
        // The Generic Host has returned even though role cleanup is still waiting for an admitted operation.
        await drain.Entered.Task.WaitAsync(token);
        drain.Release.SetResult();
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot().Roles.Single(r => r.RoleId == API_ROLE);
        Assert.Equal(RoleHealthStatus.Faulted, role.Status);
        var evidence = Assert.Single(role.Faults);
        Assert.Equal(RoleFaultStage.HostedServiceStartup, evidence.Stage);
        Assert.DoesNotContain("startup diagnostic fixture", evidence.Summary);
        Assert.Contains(nameof(FailingStartupService), evidence.Summary);
        await using var scope = app.CreateScope(token);
        Assert.Equal("required", await scope.Resolve<IMediator>().Send(new RoleQuery(), token));
    }

    [Fact]
    public async Task CriticalBackgroundExit_QuarantinesRoleWithSafeRuntimeEvidence()
    {
        var token = TestContext.Current.CancellationToken;
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await new Factory(validWorker: true, configure: services =>
        {
            services.AddSingleton(exit);
            services.AddHostedService<CriticalBackgroundService>();
        }).CreateAsync(cancellationToken: token);
        var service = app.Services.GetServices<IHostedService>().OfType<CriticalBackgroundService>().Single();
        exit.SetResult();
        await service.ExecuteTask!.WaitAsync(token);
        var role = app.Services.GetRequiredService<IRoleHealthStateProvider>().GetSnapshot().Roles.Single(r => r.RoleId == API_ROLE);
        Assert.Equal(RoleHealthStatus.Faulted, role.Status);
        Assert.Equal(RoleFaultStage.RuntimeResource, Assert.Single(role.Faults).Stage);
        Assert.DoesNotContain("background diagnostic fixture", role.Faults[0].Summary);
    }

    private sealed class DrainParticipant : IRoleLifecycleParticipant
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;

        public Task OnRoleQuarantinedAsync(string roleId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Entered.TrySetResult();
            return Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class FailingStartupService(IObservableInstanceRegistry registry, IOptions<ModuleHostedServiceOption> options,
        IServiceScopeFactory scopes, ILogger<FailingStartupService> logger) : MoHostedService(registry, options, scopes, logger)
    {
        protected override Task OnStartingAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("startup diagnostic fixture");
    }

    [RoleCriticalResource]
    private sealed class CriticalBackgroundService(TaskCompletionSource exit,
        IObservableInstanceRegistry registry, IOptions<ModuleHostedServiceOption> options,
        IServiceScopeFactory scopes, ILogger<CriticalBackgroundService> logger) : MoBackgroundService(registry, options, scopes, logger)
    {
        protected override async Task ExecuteBackgroundAsync(CancellationToken stoppingToken)
        {
            await exit.Task.WaitAsync(stoppingToken);
            throw new InvalidOperationException("background diagnostic fixture");
        }
    }

    private sealed class Factory(string mode = "Auto", string criticality = "Optional", bool combined = true,
        string appId = "worker", bool invalidShared = false, bool unsafeValidator = false, bool earlySharedRead = false,
        bool earlyScopedRead = false, bool validWorker = false, Action<IServiceCollection>? configure = null)
        : MonicaTestApplicationFactory<ApiQuery>
    {
        internal SharedStartupOptions? FirstRead { get; private set; }
        internal SharedStartupOptions? SecondRead { get; private set; }

        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApiQuery).Assembly, typeof(DomainDeclaration).Assembly, typeof(OrdinaryHandler).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            var input = new Dictionary<string, string?>
            {
                ["WorkerStartup:Attempts"] = validWorker ? "1" : "0",
                ["SharedStartup:Count"] = invalidShared ? "0" : "1",
                ["Application:RoleFaultPolicy:Mode"] = mode,
                ["Application:RoleFaultPolicy:RoleCriticalityOverrides:ordering.worker"] = criticality
            };
            if (unsafeValidator) input["NestedStartup:Values:private-key:Value"] = "private-input";
            builder.Configuration.AddInMemoryCollection(input);
            configure?.Invoke(builder.Services);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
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
            builder.AddMediator();
            builder.AddDependencyInjection();
        }
    }
}

[Configuration("WorkerStartup", Kind = ConfigurationKind.Startup, DefinitionKey = KEY, RequiredByRoles = ["ordering.worker"])]
public sealed class WorkerStartupOptions
{
    internal const string KEY = "test.worker-startup";

    [Range(1, 10)]
    public int Attempts { get; set; } = 3;
}

[Configuration("SharedStartup", Kind = ConfigurationKind.Startup, DefinitionKey = "test.shared-startup")]
public sealed class SharedStartupOptions : IValidatableObject
{
    [Range(1, 10)]
    public int Count { get; set; } = 1;

    internal int ValidationCalls { get; private set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ValidationCalls++;
        return [];
    }
}

[Configuration("NestedStartup", Kind = ConfigurationKind.Startup, DefinitionKey = "test.nested-startup", RequiredByRoles = ["ordering.worker"])]
public sealed class NestedStartupOptions
{
    public Dictionary<string, NestedRule> Values { get; set; } = [];

    public sealed class NestedRule : IValidatableObject
    {
        public string Value { get; set; } = "";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
            [new ValidationResult($"Unexpected input {Value}", [nameof(Value)])];
    }
}
