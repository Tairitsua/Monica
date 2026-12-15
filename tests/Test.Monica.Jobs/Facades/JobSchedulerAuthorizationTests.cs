using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using Test.Monica.JobScheduler.Stores.Shared;
using Xunit;
using static Monica.Modules.JobSchedulerPermissions;
using static Test.Monica.JobScheduler.Stores.Shared.StoreFixture;

namespace Test.Monica.JobScheduler.Facades;

public sealed class JobSchedulerAuthorizationTests
{
    private const string JOB = "report";
    private const string SECRET = "sample-private-value";
    private static readonly DateTimeOffset NOW = new(2026, 10, 20, 1, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static ClaimsPrincipal Operator => new(new ClaimsIdentity("operator"));
    private static JobExecutionQuery Query => new() { SchedulerScopeKey = "caller-supplied" };

    [Fact]
    public async Task Describe_WhenSchedulerIsRegistered_ShouldDeclareIndependentOperationalPermissionsAndScopeTheFacade()
    {
        await using var app = await new Factory().CreateAsync(cancellationToken: Token);
        await using var first = app.CreateScope(Token);
        await using var second = app.CreateScope(Token);
        Assert.NotSame(first.Resolve<JobSchedulerFacade>(), second.Resolve<JobSchedulerFacade>());
        var catalog = first.Resolve<IPermissionCatalog>();
        var definitions = catalog.Permissions.Where(p => p.Group == Group).ToArray();
        Assert.Equal(7, definitions.Length);
        foreach (var (name, effect, traits) in new[]
        {
            (View, PermissionEffect.Read, PermissionTraits.None),
            (ViewSensitive, PermissionEffect.Read, PermissionTraits.Sensitive),
            (Trigger, PermissionEffect.Execute, PermissionTraits.None),
            (Cancel, PermissionEffect.Execute, PermissionTraits.None),
            (UpdatePolicy, PermissionEffect.Write, PermissionTraits.None),
            (RemoveDefinition, PermissionEffect.Write, PermissionTraits.Destructive),
            (RetireOwner, PermissionEffect.Write, PermissionTraits.Destructive | PermissionTraits.HostControl)
        })
        {
            var definition = Assert.Single(definitions, p => p.Name == name);
            Assert.Equal(PermissionScope.Operational, definition.Scope);
            Assert.Equal(effect, definition.Effect);
            Assert.Equal(traits, definition.Traits);
            Assert.Equal(name == View ? PermissionResourceMode.None : PermissionResourceMode.Supported, definition.ResourceMode);
            Assert.Equal(name == View ? null : typeof(JobAuthorizationResource), definition.ResourceType);
        }
    }

    [Fact]
    public async Task Execute_WhenUnconfigured_ShouldRejectEveryEntryBeforeStoreAccessAndRecheckTheCaller()
    {
        await using var app = await new Factory().CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var store = Substitute.For<IJobSchedulerStore>();
        var facade = CreateFacade(scope, store);
        Assert.Equal(ResultStatus.Unauthorized, (await facade.CancelExecutionAsync("unknown", cancellationToken: Token)).Status);
        var batch = await facade.UpdatePoliciesAsync(new() { Items = [Item(OWNER_A), Item(OWNER_B)] }, Token);
        Assert.Equal(ResultStatus.Unauthorized, batch.Status);
        Assert.All(batch.Data!.Items, item => Assert.Equal(ResultStatus.Unauthorized, item.FailureStatus));

        using var caller = scope.Resolve<CallerPrincipalScope>().Use(Operator);
        Assert.All(await ReadAsync(facade), Denied);
        Denied(await facade.GetExecutionSensitiveDetailAsync("missing", Token));
        Denied(await facade.TriggerAsync(Request(OWNER_A), Token));
        Denied(await facade.RunRecurringNowAsync(new() { OwnerKey = OWNER_A, JobKey = JOB }, Token));
        Denied(await facade.CancelExecutionAsync("missing", cancellationToken: Token));
        Denied(await facade.UpdatePolicyAsync(OWNER_A, JOB, Item(OWNER_A).ToChange(), Token));
        Denied(await facade.RemoveDefinitionsAsync(new() { Targets = [new(new(OWNER_A, JOB), "stamp")] }, Token));
        Denied(await facade.RetireOwnerAsync(OWNER_A, "stamp", Token));
        Assert.Empty(store.ReceivedCalls());
    }

    [Fact]
    public async Task Read_WhenOnlyViewIsGranted_ShouldSerializeMetadataWithoutArgumentsOrDiagnosticText()
    {
        await using var app = await new Factory(auth =>
        {
            auth.For(View).AllowAnonymous();
            auth.For(ViewSensitive, Trigger, UpdatePolicy, RemoveDefinition, Cancel, RetireOwner).Deny("DemoReadOnly");
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        await using var fixture = await CreateAsync(false, NOW);
        await fixture.SyncAsync(OWNER_A, TriggeredDeclaration(JOB));
        await fixture.EnqueueTriggeredAsync(OWNER_A, JOB, SECRET, "instance");
        await fixture.Store.RequestCancellationAsync(SCOPE, "instance", SECRET, Token);
        var state = new JobSchedulerRuntimeState();
        state.SetScheduling(false, SECRET);
        state.SetWorker(false, SECRET);
        var facade = CreateFacade(scope, fixture.Store, state);
        Assert.All(await ReadAsync(facade), result =>
        {
            Assert.Equal(ResultStatus.Ok, result.Status);
            AssertSafe(result);
        });
        var detail = (await facade.GetExecutionAsync("instance", Token)).Data!;
        Assert.Contains(detail.History, entry => entry.NewState == JobExecutionState.Cancelled);
        var sensitive = await facade.GetExecutionSensitiveDetailAsync("instance", Token);
        Denied(sensitive);
        Assert.Null(sensitive.Data);
        Denied(await facade.TriggerAsync(Request(OWNER_A), Token));
        Denied(await facade.CancelExecutionAsync("instance", cancellationToken: Token));
    }

    [Fact]
    public async Task Execute_WhenResourceIsRequired_ShouldAuthorizeTheStoredJobAndRejectForeignOwners()
    {
        await using var app = await new Factory(OwnerRules).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        using var caller = scope.Resolve<CallerPrincipalScope>().Use(Operator);
        await using var fixture = await CreateAsync(false, NOW);
        foreach (var owner in new[] { OWNER_A, OWNER_B })
            await fixture.SyncAsync(owner, TriggeredDeclaration(JOB), RecurringDeclaration("timer"));
        await fixture.EnqueueTriggeredAsync(OWNER_B, JOB, SECRET, "other");
        var facade = CreateFacade(scope, fixture.Store);
        var triggered = await facade.TriggerAsync(Request(OWNER_A), Token);
        Assert.Equal(ResultStatus.Ok, triggered.Status);
        AssertSafe(triggered);
        var run = await facade.RunRecurringNowAsync(new() { OwnerKey = OWNER_A, JobKey = "timer" }, Token);
        Assert.Equal(ResultStatus.Ok, run.Status);
        AssertSafe(run);
        Denied(await facade.TriggerAsync(Request(OWNER_B), Token));
        Denied(await facade.RunRecurringNowAsync(new() { OwnerKey = OWNER_B, JobKey = "timer" }, Token));
        Denied(await facade.GetExecutionSensitiveDetailAsync("other", Token));
        Denied(await facade.CancelExecutionAsync("other", cancellationToken: Token));
        Denied(await facade.CancelExecutionAsync("unknown", cancellationToken: Token));
        Assert.Equal(JobExecutionState.Queued, (await fixture.Store.GetExecutionAsync(SCOPE, "other", Token))!.State);

        var id = triggered.Data!.InstanceId;
        var cancelled = await facade.CancelExecutionAsync(id, SECRET, Token);
        Assert.Equal(JobCancellationStatus.Cancelled, cancelled.Data!.Status);
        AssertSafe(cancelled);
        var sensitive = await facade.GetExecutionSensitiveDetailAsync(id, Token);
        Assert.Equal(ResultStatus.Ok, sensitive.Status);
        Assert.Equal(SECRET, sensitive.Data!.JobArgs);
        Assert.Contains(sensitive.Data.History, entry => entry.Message.Contains(SECRET));
        AssertSafe(await facade.GetExecutionAsync(id, Token));

        var preview = await facade.PreviewOwnerRetirementAsync(OWNER_A, Token);
        Denied(await facade.RetireOwnerAsync(OWNER_B, preview.Data!.Stamp, Token));
        var retirement = await facade.RetireOwnerAsync(OWNER_A, preview.Data.Stamp, Token);
        Assert.Equal(JobDefinitionMaintenanceStatus.Applied, retirement.Data!.Status);
    }

    [Fact]
    public async Task UpdatePoliciesAsync_WhenOwnersDiffer_ShouldSkipDeniedItemsAndReportACompletelyDeniedBatch()
    {
        await using var app = await new Factory(OwnerRules).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        using var caller = scope.Resolve<CallerPrincipalScope>().Use(Operator);
        await using var fixture = await CreateAsync(false, NOW);
        await fixture.SyncAsync(OWNER_A, TriggeredDeclaration(JOB));
        await fixture.SyncAsync(OWNER_B, TriggeredDeclaration(JOB));
        var facade = CreateFacade(scope, fixture.Store);
        var a = Item(OWNER_A) with { ExpectedConcurrencyStamp = (await fixture.Store.GetDefinitionAsync(SCOPE, OWNER_A, JOB, Token))!.Policy.ConcurrencyStamp };
        var b = Item(OWNER_B) with { ExpectedConcurrencyStamp = (await fixture.Store.GetDefinitionAsync(SCOPE, OWNER_B, JOB, Token))!.Policy.ConcurrencyStamp };
        Denied(await facade.UpdatePolicyAsync(OWNER_B, JOB, b.ToChange(), Token));
        var mixed = await facade.UpdatePoliciesAsync(new() { Items = [b, a] }, Token);
        Assert.Equal(ResultStatus.Ok, mixed.Status);
        Assert.Equal(ResultStatus.Forbidden, mixed.Data!.Items[0].FailureStatus);
        Assert.Equal("Access denied.", mixed.Data.Items[0].Error);
        Assert.True(mixed.Data.Items[1].IsSucceeded);
        Assert.True((await fixture.Store.GetDefinitionAsync(SCOPE, OWNER_A, JOB, Token))!.IsDisabled);
        var rejected = await facade.UpdatePoliciesAsync(new() { Items = [b] }, Token);
        Denied(rejected);
        Assert.Equal(ResultStatus.Forbidden, Assert.Single(rejected.Data!.Items).FailureStatus);
        Assert.Equal(b.ExpectedConcurrencyStamp, (await fixture.Store.GetDefinitionAsync(SCOPE, OWNER_B, JOB, Token))!.Policy.ConcurrencyStamp);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task RemoveDefinitionsAsync_WhenCancellingQueuedWork_ShouldRequireBothPermissionsForEveryTarget(bool allowCancel)
    {
        await using var app = await new Factory(auth =>
        {
            OwnerRules(auth);
            if (!allowCancel) auth.For(Cancel).Deny("DemoReadOnly");
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        using var caller = scope.Resolve<CallerPrincipalScope>().Use(Operator);
        await using var fixture = await CreateAsync(false, NOW);
        foreach (var owner in new[] { OWNER_A, OWNER_B })
        {
            await fixture.SyncAsync(owner, TriggeredDeclaration(JOB));
            await fixture.EnqueueTriggeredAsync(owner, JOB, instanceId: owner);
            await fixture.SyncAsync(owner);
        }
        var facade = CreateFacade(scope, fixture.Store);
        var both = await facade.PreviewDefinitionCleanupAsync([new(OWNER_A, JOB), new(OWNER_B, JOB)], true, Token);
        var request = both.Data!.ToRequest();
        Assert.Equal(2, request.Targets.Count);
        Denied(await facade.RemoveDefinitionsAsync(request, Token));
        Assert.NotNull(await fixture.Store.GetDefinitionAsync(SCOPE, OWNER_A, JOB, Token));
        var result = await facade.RemoveDefinitionsAsync(request with { Targets = request.Targets.Where(t => t.Id.OwnerKey == OWNER_A).ToArray() }, Token);
        if (allowCancel)
        {
            Assert.Equal(JobDefinitionMaintenanceStatus.Applied, result.Data!.Status);
            Assert.Equal(1, result.Data.CancelledCount);
        }
        else Denied(result);
        Assert.Equal(allowCancel ? JobExecutionState.Cancelled : JobExecutionState.Queued,
            (await fixture.Store.GetExecutionAsync(SCOPE, OWNER_A, Token))!.State);
        Assert.Equal(JobExecutionState.Queued, (await fixture.Store.GetExecutionAsync(SCOPE, OWNER_B, Token))!.State);
    }

    [Fact]
    public async Task Lookup_WhenAnonymousAndResourceIsRequired_ShouldNotRevealWhetherAnExecutionExists()
    {
        await using var app = await new Factory(OwnerRules).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        await using var fixture = await CreateAsync(false, NOW);
        await fixture.SyncAsync(OWNER_A, TriggeredDeclaration(JOB));
        await fixture.EnqueueTriggeredAsync(OWNER_A, JOB, SECRET, "instance");
        var facade = CreateFacade(scope, fixture.Store);
        foreach (var id in new[] { "instance", "missing" })
        {
            Denied(await facade.CancelExecutionAsync(id, cancellationToken: Token));
            Denied(await facade.GetExecutionSensitiveDetailAsync(id, Token));
        }
        Assert.Equal(JobExecutionState.Queued, (await fixture.Store.GetExecutionAsync(SCOPE, "instance", Token))!.State);
    }

    [Fact]
    public async Task RemoveDefinitionsAsync_WhenOnlySecondCancellationIsDenied_ShouldNotTouchStoreUnlessCancellationIsOmitted()
    {
        await using var app = await new Factory(auth =>
        {
            auth.For(RemoveDefinition).RequireAuthenticated();
            auth.For(Cancel).RequireAuthenticated().AddResourceRequirement<JobAuthorizationResource>(
                new AssertionRequirement(context => context.Resource is JobAuthorizationResource { OwnerKey: OWNER_A }));
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        using var caller = scope.Resolve<CallerPrincipalScope>().Use(Operator);
        var store = Substitute.For<IJobSchedulerStore>();
        store.RemoveDefinitionsAsync(SCOPE, Arg.Any<JobDefinitionCleanupRequest>(), Token)
            .Returns(new JobDefinitionMaintenanceResult { Status = JobDefinitionMaintenanceStatus.Applied });
        var facade = CreateFacade(scope, store);
        var request = new JobDefinitionCleanupRequest
        {
            Targets = [new(new(OWNER_A, JOB), "stamp-a"), new(new(OWNER_B, JOB), "stamp-b")],
            CancelQueued = true
        };
        Denied(await facade.RemoveDefinitionsAsync(request, Token));
        Assert.Empty(store.ReceivedCalls());

        var result = await facade.RemoveDefinitionsAsync(request with { CancelQueued = false }, Token);
        Assert.Equal(JobDefinitionMaintenanceStatus.Applied, result.Data!.Status);
        Assert.Single(store.ReceivedCalls());
    }

    [Fact]
    public async Task Execute_WhenStoreThrowsUnexpectedErrors_ShouldKeepDiagnosticsOffAllFailurePaths()
    {
        await using var app = await new Factory(auth => auth.ForGroup(Group).AllowAnonymous()).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var store = Substitute.For<IJobSchedulerStore>();
        store.GetExecutionAsync(SCOPE, "instance", Token).Returns(Task.FromException<JobExecutionInstance?>(new InvalidOperationException(SECRET)));
        store.UpdatePolicyAsync(SCOPE, OWNER_A, JOB, Arg.Any<JobPolicyChange>(), Token)
            .Returns(Task.FromException<JobPolicy>(new IOException(SECRET)));
        var facade = CreateFacade(scope, store);
        var read = await facade.GetExecutionAsync("instance", Token);
        var update = await facade.UpdatePolicyAsync(OWNER_A, JOB, Item(OWNER_A).ToChange(), Token);
        Assert.Equal(ResultStatus.InternalError, read.Status);
        Assert.Equal(ResultStatus.InternalError, update.Status);
        AssertSafe(read);
        AssertSafe(update);
        var batch = await facade.UpdatePoliciesAsync(new() { Items = [Item(OWNER_A)] }, Token);
        Assert.Equal(ResultStatus.InternalError, Assert.Single(batch.Data!.Items).FailureStatus);
        AssertSafe(batch);
    }

    private static void OwnerRules(ModuleAuthorizationOption auth)
    {
        auth.For(View).AllowAnonymous();
        auth.For(Trigger, Cancel, UpdatePolicy, ViewSensitive, RemoveDefinition, RetireOwner)
            .RequireAuthenticated().AddResourceRequirement<JobAuthorizationResource>(permission =>
                new AssertionRequirement(context => context.Resource is JobAuthorizationResource target &&
                    target.SchedulerScopeKey == SCOPE && target.OwnerKey == OWNER_A &&
                    (permission.Name == RetireOwner ? target.JobKey is null : target.JobKey is JOB or "timer")));
    }

    private static JobTriggerRequest Request(string owner) => new() { OwnerKey = owner, JobKey = JOB, JobArgs = SECRET };

    private static JobPolicyBatchUpdateItem Item(string owner) => new()
    {
        OwnerKey = owner, JobKey = JOB, ExpectedConcurrencyStamp = "stamp",
        Overrides = new JobPolicyOverrides { DisabledOverride = true }
    };

    private static async Task<IResultEnvelope[]> ReadAsync(JobSchedulerFacade facade) =>
    [
        await facade.GetRuntimeOverviewAsync(Token),
        await facade.GetOverviewAsync(Token),
        await facade.QueryDefinitionsAsync(new(), Token),
        await facade.QueryOperationalSummariesAsync(new(), Token),
        await facade.GetOperationalSummaryAsync(new(OWNER_A, JOB), Token),
        await facade.GetDefinitionAsync(new(OWNER_A, JOB), Token),
        await facade.QueryExecutionsAsync(Query, Token),
        await facade.GetExecutionSampleAsync(Query, Token),
        await facade.GetExecutionAnalyticsAsync(new JobExecutionAnalyticsQuery { StartTimeUtc = NOW.AddHours(-1), EndTimeUtc = NOW.AddHours(1) }, Token),
        await facade.GetExecutionDistributionAsync(Query, cancellationToken: Token),
        await facade.GetExecutionAsync("instance", Token),
        await facade.QueryDefinitionCleanupAsync(new(), Token),
        await facade.PreviewDefinitionCleanupAsync([new(OWNER_A, JOB)], false, Token),
        await facade.PreviewOwnerRetirementAsync(OWNER_A, Token)
    ];

    private static void Denied(IResultEnvelope result)
    {
        Assert.Equal(ResultStatus.Forbidden, result.Status);
        Assert.Equal("Access denied.", result.Message);
    }

    private static void AssertSafe(IResultEnvelope result)
    {
        var json = JsonSerializer.Serialize(result, result.GetType());
        Assert.DoesNotContain(SECRET, json);
        Assert.DoesNotContain("\"jobArgs\"", json, StringComparison.OrdinalIgnoreCase);
    }

    private static JobSchedulerFacade CreateFacade(MonicaTestScope scope, IJobSchedulerStore store,
        JobSchedulerRuntimeState? runtime = null) =>
        new(store, Options.Create(new ModuleJobSchedulerOption { SchedulerScopeKey = SCOPE, ProjectName = OWNER_A }),
            TimeProvider.System, runtime ?? new(), NullLogger<JobSchedulerFacade>.Instance,
            scope.Resolve<IPermissionAuthorizer>(), scope.Resolve<IPermissionCatalog>());

    private sealed class Factory(Action<ModuleAuthorizationOption>? rules = null)
        : MonicaTestApplicationFactory<JobSchedulerAuthorizationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => _ => false;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddJobScheduler(options => options.ProjectName = "scheduler-auth-tests")
                .UseInMemoryStore().UseSchedulerScope(SCOPE);
            builder.AddAuthorization(auth => rules?.Invoke(auth));
        }
    }
}
