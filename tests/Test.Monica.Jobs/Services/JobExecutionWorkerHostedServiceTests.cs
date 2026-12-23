using Monica.Testing.Time;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.ApplicationRoles;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.HostedService.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Core.ObservableInstance.Services;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Providers;
using Monica.JobScheduler.Services;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;
using NSubstitute;
using Test.Monica.JobScheduler.Stores.Shared;
using Xunit;

namespace Test.Monica.JobScheduler.Services;

public sealed partial class JobExecutionWorkerHostedServiceTests
{
    private const string OWNER = StoreFixture.OWNER_A;
    private const string WORKER_INSTANCE = "worker-instance-1";
    private static readonly DateTimeOffset NOW = new(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExecuteLease_WhenLeaseRenewalIsLost_ShouldCancelCooperativeJobWithoutCompletion()
    {
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationObservingRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationObservingRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        store.RenewLeaseAsync(
                Arg.Any<JobLeaseKey>(),
                Arg.Any<TimeSpan>(),
                Arg.Any<CancellationToken>())
            .Returns(new JobLeaseRenewalResult { Status = JobLeaseRenewalStatus.Lost });
        var (worker, options) = CreateWorker(
            store,
            [definition],
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            configure: null, timeProvider: time);

        var attempt = worker.ExecuteLeaseAsync(
            CreateLease(definition.Declaration.JobKey, options.Value.ExecutionLeaseDuration),
            TestContext.Current.CancellationToken);
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        time.Advance(options.Value.ExecutionLeaseRenewInterval);
        await attempt.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await store.Received(1).RenewLeaseAsync(
            Arg.Any<JobLeaseKey>(),
            Arg.Any<TimeSpan>(),
            Arg.Any<CancellationToken>());
        await store.DidNotReceive().CompleteAttemptAsync(
            Arg.Any<JobAttemptCompletion>(),
            Arg.Any<CancellationToken>());
        probe.Exited.Task.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteLease_WhenLocalJobIsMissing_ShouldCompleteAttemptAsFailed()
    {
        using var host = Host.CreateApplicationBuilder().Build();
        var store = Substitute.For<IJobSchedulerStore>();
        store.CompleteAttemptAsync(
                Arg.Any<JobAttemptCompletion>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new JobAttemptCompletionResult
            {
                Status = JobAttemptCompletionStatus.Applied
            }));
        var (worker, options) = CreateWorker(
            store,
            [],
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            configure: null);

        var attempt = worker.ExecuteLeaseAsync(
            CreateLease("jobs.missing", options.Value.ExecutionLeaseDuration),
            TestContext.Current.CancellationToken);
        await attempt.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await store.Received(1).CompleteAttemptAsync(
            Arg.Is<JobAttemptCompletion>(completion =>
                completion.Outcome == JobAttemptOutcome.Failed
                && completion.Message!.Contains("Local worker does not contain job 'jobs.missing'", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        await store.DidNotReceive().ReleaseLeaseAsync(
            Arg.Any<JobLeaseKey>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteLease_WhenShutdownBeginsAfterExecutionCompletes_ShouldCompleteTheAttempt()
    {
        var probe = new CompletionProbe();
        using var host = CreateJobHost<CompletingRecurringJob, CompletionProbe>(probe);
        var definition = CreateDefinition<CompletingRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        using var workerStop = new CancellationTokenSource();
        store.CompleteAttemptAsync(
                Arg.Any<JobAttemptCompletion>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                // Shutdown starts only once the worker has observed the successful user-code outcome.
                workerStop.Cancel();
                return Task.FromResult(new JobAttemptCompletionResult
                {
                    Status = JobAttemptCompletionStatus.Applied
                });
            });
        var (worker, options) = CreateWorker(
            store,
            [definition],
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            configure: null);

        var attempt = worker.ExecuteLeaseAsync(
            CreateLease(definition.Declaration.JobKey, options.Value.ExecutionLeaseDuration),
            workerStop.Token);
        await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        probe.Completion.TrySetResult();
        await attempt.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await store.Received(1).CompleteAttemptAsync(
            Arg.Is<JobAttemptCompletion>(completion => completion.Outcome == JobAttemptOutcome.Succeeded),
            Arg.Any<CancellationToken>());
        await store.DidNotReceive().ReleaseLeaseAsync(
            Arg.Any<JobLeaseKey>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RuntimeQuarantine_WaitsForAcceptedLeaseAndSuppressesFurtherOwnerClaims()
    {
        var token = TestContext.Current.CancellationToken;
        var time = new ControllableTimeProvider(NOW);
        var probe = new CancellationProbe();
        using var host = CreateJobHost<CancellationIgnoringRecurringJob, CancellationProbe>(probe);
        var definition = CreateDefinition<CancellationIgnoringRecurringJob>();
        var store = Substitute.For<IJobSchedulerStore>();
        store.GetClaimableOwnersAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([OWNER]));
        store.ClaimAsync(Arg.Any<JobClaimRequest>(), Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<JobExecutionLease>>([CreateLease(definition.Declaration.JobKey, TimeSpan.FromMinutes(1))]));
        var activation = Substitute.For<ITypeActivationPolicy>();
        var health = Substitute.For<IRoleHealthStateProvider>();
        health.GetSnapshot().Returns(new RoleHealthSnapshot("test", "test", null, RoleFaultPolicyMode.Auto, true,
            [new("ordering.worker", "ordering", OWNER, "test", RoleCriticality.Optional, null, RoleHealthStatus.Faulted, NOW, [])]));
        var (worker, _) = CreateWorker(store, [definition], host.Services.GetRequiredService<IServiceScopeFactory>(),
            settings => settings.WorkerConcurrency = 1, timeProvider: time, activation: activation, roleHealth: health);
        using (worker)
        {
            await worker.StartAsync(token);
            await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            try
            {
                activation.SuspendedWorkloadOwners.Returns([OWNER]);
                var drain = worker.OnRoleQuarantinedAsync("ordering.worker", token);
                Assert.False(drain.IsCompleted);
                await store.Received(1).ClaimAsync(Arg.Any<JobClaimRequest>(), Arg.Any<CancellationToken>());
                probe.Release.TrySetResult();
                await drain.WaitAsync(TimeSpan.FromSeconds(5), token);
                await store.Received(1).CompleteAttemptAsync(Arg.Any<JobAttemptCompletion>(), Arg.Any<CancellationToken>());
            }
            finally { probe.Release.TrySetResult(); await worker.StopAsync(token); }
        }
    }

    private static IHost CreateJobHost<TJob, TProbe>(TProbe probe)
        where TJob : class, IJob
        where TProbe : class
    {
        var hostBuilder = Host.CreateApplicationBuilder();
        hostBuilder.Services.AddSingleton(probe);
        hostBuilder.Services.AddScoped<TJob>();
        hostBuilder.AddMonica(monica => monica.AddExecutionPipeline());
        return hostBuilder.Build();
    }

    private static LocalJobDefinition CreateDefinition<TJob>() where TJob : IJob => new()
    {
        OwnerKey = OWNER,
        JobClrType = typeof(TJob),
        Declaration = StoreFixture.RecurringDeclaration(typeof(TJob).FullName!)
    };

    private static (JobExecutionWorkerHostedService Worker, OptionsWrapper<ModuleJobSchedulerOption> Options)
        CreateWorker(
            IJobSchedulerStore store,
            IReadOnlyList<LocalJobDefinition> definitions,
            IServiceScopeFactory scopeFactory,
            Action<ModuleJobSchedulerOption>? configure,
            JobSchedulerRuntimeState? runtime = null,
            TimeProvider? timeProvider = null,
            ITypeActivationPolicy? activation = null, IRoleHealthStateProvider? roleHealth = null)
    {
        var options = new OptionsWrapper<ModuleJobSchedulerOption>(new ModuleJobSchedulerOption
        {
            SchedulerScopeKey = StoreFixture.SCOPE,
            ProjectName = OWNER,
            WorkerInstanceId = WORKER_INSTANCE
        });
        configure?.Invoke(options.Value);
        ModuleJobScheduler.ValidateRuntimeOptions(options.Value);
        var schedulerOptions = Options.Create(options.Value);
        var orchestrator = new JobOrchestrator(
            scopeFactory,
            new JobExecutor(),
            new JobRegistry(definitions, NullLogger<JobRegistry>.Instance),
            store,
            schedulerOptions,
            NullLogger<JobOrchestrator>.Instance);
        var worker = new JobExecutionWorkerHostedService(
            store,
            JobOwnerSnapshot.CreateLocal(options.Value, definitions, activation),
            orchestrator,
            runtime ?? new JobSchedulerRuntimeState(),
            timeProvider ?? TimeProvider.System,
            schedulerOptions,
            new ObservableInstanceRegistry(Options.Create(new ModuleObservableInstanceOption())),
            Options.Create(new ModuleHostedServiceOption()),
            scopeFactory,
            NullLogger<JobExecutionWorkerHostedService>.Instance, activation: activation, roleHealth: roleHealth);
        return (worker, options);
    }

    private static JobLeaseRenewalResult CreateActiveRenewal(TimeSpan? leaseDuration = null) => new()
    {
        Status = JobLeaseRenewalStatus.Active,
        GrantedAtUtc = NOW,
        LeaseExpiresAtUtc = NOW.Add(leaseDuration ?? TimeSpan.FromMinutes(1))
    };

    private static JobExecutionLease CreateLease(
        string jobKey,
        TimeSpan executionTimeout,
        TimeSpan? leaseDuration = null)
    {
        return new JobExecutionLease
        {
            Execution = new JobExecutionInstance
            {
                InstanceId = "execution-1",
                Template = new JobExecutionTemplate
                {
                    SchedulerScopeKey = StoreFixture.SCOPE,
                    OwnerKey = OWNER,
                    JobKey = jobKey,
                    JobName = jobKey,
                    JobType = JobType.Recurring,
                    MaxConcurrency = 1,
                    MaxExecutionTimeout = executionTimeout
                },
                AvailableAtUtc = NOW,
                State = JobExecutionState.Running,
                CreatedAtUtc = NOW,
                StartedAtUtc = NOW,
                LeaseExpiresAtUtc = NOW.Add(leaseDuration ?? TimeSpan.FromMinutes(1))
            },
            GrantedAtUtc = NOW,
            LeaseKey = new JobLeaseKey
            {
                SchedulerScopeKey = StoreFixture.SCOPE,
                InstanceId = "execution-1",
                WorkerInstanceId = WORKER_INSTANCE,
                LeaseToken = "lease-token"
            }
        };
    }

    private sealed class CancellationProbe
    {
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class CompletionProbe
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Completion { get; } = new();
    }

    private sealed class BlockingCancellationProbe
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CallbackEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource CallbackExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseCallback { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class BlockingCancellationRecurringJob(BlockingCancellationProbe probe) : IJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() =>
            {
                probe.CallbackEntered.TrySetResult();
                probe.ReleaseCallback.Task.GetAwaiter().GetResult();
                probe.CallbackExited.TrySetResult();
            });
            probe.Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                probe.Exited.TrySetResult();
            }
        }
    }

    private sealed class CompletingRecurringJob(CompletionProbe probe) : IJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            probe.Started.TrySetResult();
            return probe.Completion.Task;
        }
    }

    private sealed class CancellationObservingRecurringJob(CancellationProbe probe) : IJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            probe.Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            finally
            {
                probe.Exited.TrySetResult();
            }
        }
    }

    private sealed class CancellationIgnoringRecurringJob(CancellationProbe probe) : IJob
    {
        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => probe.Cancelled.TrySetResult());
            probe.Started.TrySetResult();
            try
            {
                await probe.Release.Task;
            }
            finally
            {
                probe.Exited.TrySetResult();
            }
        }
    }

    private sealed class SynchronouslyBlockingRecurringJob(CancellationProbe probe) : IJob
    {
        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            probe.Started.TrySetResult();
            try
            {
                probe.Release.Task.GetAwaiter().GetResult();
                return Task.CompletedTask;
            }
            finally
            {
                probe.Exited.TrySetResult();
            }
        }
    }
}
