using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Annotations;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.Providers;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.JobScheduler.Stores.Shared;
using Xunit;

namespace Test.Monica.JobScheduler.Modules;

public sealed class ManualJobSchedulerTests
{
    private const string SCOPE = "manual-tests";
    private const string OWNER = "local-owner";

    [Fact]
    public async Task ManualHost_ShouldRunExplicitRecurringWorkLocallyWithoutOpeningSharedStore()
    {
        var probe = new Probe();
        var time = new StoreFixture.ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 0, 0, 0, TimeSpan.Zero));
        await using var host = await new ManualFactory(probe, time, polling: true, grantTrigger: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var store = Assert.IsType<InMemoryJobSchedulerStore>(host.Services.GetRequiredService<IJobSchedulerStore>());
        time.Advance(TimeSpan.FromDays(2));
        await host.Services.GetRequiredService<JobSchedulingHostedService>().ScheduleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, (await store.QueryExecutionsAsync(new JobExecutionQuery { SchedulerScopeKey = SCOPE }, TestContext.Current.CancellationToken)).TotalCount);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<JobSchedulerFacade>();
        var result = await facade.RunRecurringNowAsync(new JobRecurringRunNowRequest
        {
            OwnerKey = OWNER, JobKey = typeof(Recurring).FullName!, InstanceId = "explicit-recurring"
        }, TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.Ok, result.Status);
        await probe.RecurringCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, probe.RecurringRuns);
        Assert.Equal(0, probe.SharedOpens);
        var overview = (await facade.GetRuntimeOverviewAsync(TestContext.Current.CancellationToken)).Data!;
        Assert.False(overview.Configuration.AutonomousWork);
        Assert.Equal("InMemory", overview.Store.Kind);
        Assert.True(overview.LocalPlane.SchedulingReady);
        Assert.Contains(host.Services.GetRequiredService<MonicaApplication>().ActivationResources,
            resource => resource.ImplementationType == typeof(Recurring) && resource.Mode == ActivationMode.Manual);
        await using var other = await new ManualFactory(new Probe(), time, polling: false).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotSame(store, other.Services.GetRequiredService<IJobSchedulerStore>());
    }

    [Fact]
    public async Task ManualHost_ShouldPreserveDelayAndRetryThroughNativeExecutionWorker()
    {
        var probe = new Probe();
        var time = new StoreFixture.ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 0, 0, 0, TimeSpan.Zero));
        await using var host = await new ManualFactory(probe, time, polling: false).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var store = host.Services.GetRequiredService<IJobSchedulerStore>();
        // Use a fresh worker after stopping background polling; a stopped worker must reject new execution.
        await host.Services.GetRequiredService<JobExecutionWorkerHostedService>()
            .StopAsync(TestContext.Current.CancellationToken);
        using var worker = ActivatorUtilities.CreateInstance<JobExecutionWorkerHostedService>(host.Services);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        var denied = await scope.Resolve<JobSchedulerFacade>().TriggerAsync(new()
        {
            OwnerKey = OWNER, JobKey = typeof(Retrying).FullName!, JobArgs = "{}"
        }, TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.Forbidden, denied.Status);
        var instance = await host.Services.GetRequiredService<IJobManager>().EnqueueAsync<Retrying, Arguments>(new Arguments(7),
            delay: TimeSpan.FromHours(1), cancellationToken: TestContext.Current.CancellationToken);
        async Task<IReadOnlyList<JobExecutionLease>> Claim() => await store.ClaimAsync(new JobClaimRequest
        {
            SchedulerScopeKey = SCOPE, OwnerKey = OWNER, WorkerInstanceId = "test-worker",
            JobKeys = [typeof(Retrying).FullName!], LeaseDuration = TimeSpan.FromMinutes(1), MaxCount = 1
        }, TestContext.Current.CancellationToken);
        Assert.Empty(await Claim());
        Assert.Equal(0, probe.TriggeredRuns);
        time.Advance(TimeSpan.FromHours(1));
        await worker.ExecuteLeaseAsync(Assert.Single(await Claim()), TestContext.Current.CancellationToken);
        Assert.Equal(1, probe.TriggeredRuns);
        Assert.Equal(JobExecutionState.Queued, (await store.GetExecutionAsync(SCOPE, instance, TestContext.Current.CancellationToken))!.State);
        Assert.Empty(await Claim());
        time.Advance(TimeSpan.FromMinutes(1));
        await worker.ExecuteLeaseAsync(Assert.Single(await Claim()), TestContext.Current.CancellationToken);
        Assert.Equal(2, probe.TriggeredRuns);
        Assert.Equal(JobExecutionState.Succeeded, (await store.GetExecutionAsync(SCOPE, instance, TestContext.Current.CancellationToken))!.State);
        Assert.Equal(0, probe.SharedOpens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteRecurringJobAsync_ShouldBindOnlyTheScopedAttemptAndLeaveNoHistory(bool fail)
    {
        var token = TestContext.Current.CancellationToken;
        const string instance = "synthetic-recurring";
        var probe = new Probe
        {
            OnRecurring = (id, cancellation) =>
            {
                Assert.Equal(instance, id);
                Assert.Equal(token, cancellation);
                if (fail) throw new InvalidOperationException("Attempt failed");
            }
        };
        await using var host = await new ManualFactory(probe, TimeProvider.System, polling: false)
            .CreateAsync(cancellationToken: token);
        await using var scope = host.CreateScope(token);
        var context = scope.Resolve<IJobExecutionContext>();

        if (fail)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => scope.ExecuteRecurringJobAsync<Recurring>(instance));
            Assert.Equal("Attempt failed", error.Message);
        }
        else
        {
            await scope.ExecuteRecurringJobAsync<Recurring>(instance);
        }

        Assert.Equal(1, probe.RecurringRuns);
        Assert.Throws<InvalidOperationException>(() => context.InstanceId);
        Assert.Null(await scope.Resolve<IJobSchedulerStore>().GetExecutionAsync(SCOPE, instance, token));
        Assert.Equal(0, probe.SharedOpens);
    }

    [Fact]
    public async Task Enqueue_UsesExplicitJobTypesAndStableKeysAndBindsTheAttemptContext()
    {
        var token = TestContext.Current.CancellationToken;
        var probe = new Probe();
        var time = new StoreFixture.ManualTimeProvider(new DateTimeOffset(2026, 10, 24, 0, 0, 0, TimeSpan.Zero));
        await using var host = await new ManualFactory(probe, time, polling: true).CreateAsync(cancellationToken: token);
        var manager = host.Services.GetRequiredService<IJobManager>();
        var store = host.Services.GetRequiredService<IJobSchedulerStore>();
        const string instance = "manual-signal";
        Assert.Equal(instance, await manager.EnqueueAsync<Signal>(instanceId: instance, cancellationToken: token));
        Assert.Equal(instance, await probe.SignalReceived.Task.WaitAsync(TimeSpan.FromSeconds(10), token));
        Assert.Equal(instance, await manager.EnqueueAsync<Signal>(instanceId: instance, cancellationToken: token));
        var saved = await store.GetExecutionAsync(SCOPE, instance, token);
        Assert.Equal("signal", saved!.Template.JobKey);
        Assert.Null(saved.JobArgs);

        await manager.EnqueueAsync<Other, Arguments>(new Arguments(37), cancellationToken: token);
        Assert.Equal(37, await probe.Received.Task.WaitAsync(TimeSpan.FromSeconds(10), token));
        Assert.Equal(0, probe.TriggeredRuns);
        Assert.Equal(1, probe.Signals);
    }

    private sealed class ManualFactory(Probe probe, TimeProvider time, bool polling, bool grantTrigger = false) : MonicaTestApplicationFactory<ManualJobSchedulerTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => { options.AutonomousWork = false; options.DeploymentScope = SCOPE; });
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            builder.AddModule<Selection, SelectionOptions>();
            builder.AddAuthorization(auth =>
            {
                auth.For(JobSchedulerPermissions.View).AllowAnonymous();
                if (grantTrigger) auth.For(JobSchedulerPermissions.Trigger).AllowAnonymous();
                else auth.For(JobSchedulerPermissions.Trigger).Deny("DemoReadOnly");
            });
            builder.AddJobScheduler(options =>
            {
                options.ProjectName = OWNER;
                options.WorkerPollInterval = polling ? TimeSpan.FromMilliseconds(5) : TimeSpan.FromDays(1);
                options.ExecutionRetryDelay = TimeSpan.FromMinutes(1);
            }).PostConfigureServices(context => context.Services.AddSingleton<IJobSchedulerStore>(_ =>
            {
                Interlocked.Increment(ref probe.SharedOpens);
                throw new InvalidOperationException("The configured shared provider must not be opened by a Manual host.");
            }));
        }
        protected override void ConfigureHost(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder)
        {
            builder.Services.AddSingleton(probe);
            builder.Services.AddSingleton(time);
        }
    }

    public sealed class Selection : MonicaModule<SelectionOptions>, IApplicationCompositionModule
    {
        public void PrepareApplication(IMonicaBuilder builder, IHostApplicationBuilder hostBuilder) => Application.SetTypeActivationPolicy(new Policy());
        public void RegisterApplication(IMonicaBuilder builder, IHostApplicationBuilder hostBuilder) { }
    }
    public sealed class SelectionOptions : ModuleOptions<Selection>;
    private sealed class Policy : ITypeActivationPolicy
    {
        public ActivationMode GetActivation(Type implementationType, TypeActivationKind kind, Type? registrationOwner = null) =>
            kind == TypeActivationKind.Job && implementationType != typeof(Recurring) && implementationType != typeof(Retrying)
                && implementationType != typeof(Signal) && implementationType != typeof(Other)
                ? ActivationMode.Disabled : kind is TypeActivationKind.Service or TypeActivationKind.Endpoint
                    ? ActivationMode.Automatic : ActivationMode.Manual;
        public string? GetWorkloadOwner(Type implementationType, Type? registrationOwner = null) => null;
    }
    private sealed class Probe
    {
        internal int SharedOpens;
        internal int RecurringRuns;
        internal Action<string, CancellationToken>? OnRecurring { get; init; }
        internal int TriggeredRuns;
        internal int Signals;
        internal TaskCompletionSource<string> SignalReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<int> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource RecurringCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed record Arguments(int Value);
    [JobConfig(CronSchedule = "* * * * * *")]
    private sealed class Recurring(Probe probe, IJobExecutionContext context) : IJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref probe.RecurringRuns);
            probe.OnRecurring?.Invoke(context.InstanceId, cancellationToken);
            probe.RecurringCompleted.TrySetResult();
            return Task.CompletedTask;
        }
    }
    [JobConfig(JobKey = "signal")]
    private sealed class Signal(Probe probe, IJobExecutionContext context) : IJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref probe.Signals);
            await context.RecordExecutionLogAsync("Signal received", cancellationToken: cancellationToken);
            probe.SignalReceived.TrySetResult(context.InstanceId);
        }
    }

    private sealed class Other(Probe probe) : IJob<Arguments>
    {
        public Task ExecuteAsync(Arguments args, CancellationToken cancellationToken)
        {
            probe.Received.TrySetResult(args.Value);
            return Task.CompletedTask;
        }
    }

    [JobConfig(RetryCount = 1)]
    private sealed class Retrying(Probe probe) : IJob<Arguments>
    {
        public Task ExecuteAsync(Arguments args, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref probe.TriggeredRuns) == 1) throw new InvalidOperationException("Retry this explicit job.");
            return Task.CompletedTask;
        }
    }
}
