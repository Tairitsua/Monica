using System.Runtime.ExceptionServices;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Diagnostics.Services;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Core.Modularity.Services.Support;
using Monica.Core.TypeDiscovery.Models;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

[Collection(BlockingConcurrencyCollection.Name)]
public sealed class ModuleStartupWorkTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);

    [Fact]
    public void AddMonica_WhenOneWorkerServesDifferentBarriers_ShouldPublishEachResultOnceAtItsOwnBoundary()
    {
        var publications = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 1);
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options =>
            {
                options.ConfigureServicesWork.Add(new("last", static () => { },
                    ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion, () => publications.Add("final")));
                options.ConfigureServicesWork.Add(new("first", static () => { },
                    ModuleStartupWorkBarrier.BeforeTypeDiscovery, () => publications.Add("early")));
                options.TypeDiscoveryReached = () => publications.Add("discovery");
                options.AddTypeDiscoveryWork("middle", static () => { }, () => publications.Add("middle"),
                    ModuleStartupWorkBarrier.BeforePostConfigureServices);
                options.PostConfigureReached = () => publications.Add("post");
            });
        });

        publications.Should().Equal("early", "discovery", "middle", "post", "final");
    }

    [Fact]
    public void Diagnostics_AfterStartupWorkCompletes_ShouldKeepSerialAndWorkerDurationsSeparate()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModuleSystem();
            AddProbeOne(monica, options => options.AddConfigureServicesWork(
                "diagnostic-work",
                static () => { }));
        });

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();
        var composition = application.Profiling.GetCompositionPerformance();
        var key = ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne));
        var module = host.Services.GetRequiredService<ModuleDiagnosticsService>()
            .GetSnapshot().Modules.Single(item => item.ModuleKey == key);
        var executions = composition.ModulePhaseExecutions.Where(item => item.ModuleKey == key).ToArray();
        var work = composition.StartupWorkItems.Should().ContainSingle().Subject;

        composition.StartupWorkBarriers.Select(static checkpoint => checkpoint.Barrier).Should().Equal(
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion);
        module.SerialCallbackDurationMs.Should().Be(executions.Sum(static execution => execution.DurationMs));
        module.StartupWorkDurationMs.Should().Be(work.ExecutionDurationMs);
        executions.Should().Contain(static execution =>
            execution.Phase == ModulePhase.DeclareTypeDiscovery);
        composition.AggregateSerialModuleDurationMs.Should()
            .Be(composition.ModulePhaseExecutions.Sum(static execution => execution.DurationMs));
        work.Name.Should().Be("diagnostic-work");
        work.ModuleKey.Should().Be(module.ModuleKey);
        work.ModuleTypeName.Should().Be(module.TypeName);
        module.RegistrationOrder.Should().Be(work.ModuleRegistrationOrder);
        work.OriginPhase.Should().Be(ModulePhase.ConfigureServices);
        work.Barrier.Should().Be(ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion);
        work.Status.Should().Be(ModuleStartupWorkStatus.Succeeded);
        work.StartedOffsetMs.Should().NotBeNull();
        work.CompletedOffsetMs.Should().NotBeNull();
        work.StartedAtUtc.Should().NotBeNull();
        work.CompletedAtUtc.Should().NotBeNull();
        work.SubmittedOffsetMs.Should().BeLessThanOrEqualTo(work.StartedOffsetMs!.Value);
        work.StartedOffsetMs.Value.Should().BeLessThanOrEqualTo(work.CompletedOffsetMs!.Value);
        work.SubmittedAtUtc.Should().BeOnOrBefore(work.StartedAtUtc!.Value);
        work.StartedAtUtc.Value.Should().BeOnOrBefore(work.CompletedAtUtc!.Value);
        composition.SystemPhases.Should().OnlyContain(phase =>
            phase.StartedOffsetMs >= 0
            && phase.StartedOffsetMs <= phase.CompletedOffsetMs
            && phase.CompletedOffsetMs <= composition.ElapsedDurationMs);
        composition.ModulePhaseExecutions.Should().OnlyContain(execution =>
            execution.StartedOffsetMs >= 0
            && execution.StartedOffsetMs <= execution.CompletedOffsetMs
            && execution.CompletedOffsetMs <= composition.ElapsedDurationMs);
        composition.StartupWorkItems.Should().OnlyContain(item =>
            item.SubmittedOffsetMs >= 0
            && item.StartedOffsetMs.HasValue
            && item.CompletedOffsetMs.HasValue
            && item.SubmittedOffsetMs <= item.StartedOffsetMs.Value
            && item.StartedOffsetMs.Value <= item.CompletedOffsetMs.Value
            && item.CompletedOffsetMs.Value <= composition.ElapsedDurationMs);
        composition.StartupWorkBarriers.Should().OnlyContain(checkpoint =>
            checkpoint.EnteredOffsetMs >= 0
            && checkpoint.EnteredOffsetMs <= checkpoint.ReleasedOffsetMs
            && checkpoint.ReleasedOffsetMs <= composition.ElapsedDurationMs);
    }

    [Fact]
    public void Diagnostics_WhenStartupWorkFails_ShouldPreserveTheTerminalFailureWithinTheTimeline()
    {
        var profiler = new ModuleInitializationProfiler();
        profiler.StartModuleSystem();
        var scheduler = new ModuleStartupWorkScheduler(maxConcurrency: 1);
        scheduler.Schedule(
            typeof(StartupWorkProbeModuleOne),
            ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne)),
            registrationOrder: 1,
            "failed-work",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeTypeDiscovery,
            static () => throw new InvalidOperationException("diagnostic-work-failure"));

        var checkpoint = scheduler.ReachBarrier(
            ModuleStartupWorkBarrier.BeforeTypeDiscovery);
        checkpoint!.HasFailures.Should().BeTrue();
        profiler.AttachStartupWorkDiagnostics(scheduler);
        profiler.StopModuleSystem();

        var composition = profiler.GetCompositionPerformance();
        var failed = composition.StartupWorkItems.Should().ContainSingle().Subject;
        failed.Status.Should().Be(ModuleStartupWorkStatus.Failed);
        failed.ErrorMessage.Should().Contain("diagnostic-work-failure");
        failed.SubmittedOffsetMs.Should().BeGreaterThanOrEqualTo(0);
        failed.StartedOffsetMs.Should().NotBeNull();
        failed.CompletedOffsetMs.Should().NotBeNull();
        failed.SubmittedOffsetMs.Should().BeLessThanOrEqualTo(failed.StartedOffsetMs!.Value);
        failed.StartedOffsetMs.Value.Should().BeLessThanOrEqualTo(failed.CompletedOffsetMs!.Value);
        failed.CompletedOffsetMs.Value.Should().BeLessThanOrEqualTo(composition.ElapsedDurationMs);
    }

    [Fact]
    public async Task Diagnostics_WhenBarrierHasCompletedAndPendingWork_ShouldIdentifyExactBarrierReleaser()
    {
        var completedBeforeCheckpoint = NewSignal();
        var checkpointEntered = NewSignal();
        using var blocker = new WorkGate(expectedEntrants: 1);
        var profiler = new ModuleInitializationProfiler();
        profiler.StartModuleSystem();
        var scheduler = new ModuleStartupWorkScheduler(maxConcurrency: 1);
        var moduleKey = ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne));
        scheduler.Schedule(
            typeof(StartupWorkProbeModuleOne),
            moduleKey,
            1,
            "completed-before-checkpoint",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeTypeDiscovery,
            () => completedBeforeCheckpoint.TrySetResult());
        scheduler.Schedule(
            typeof(StartupWorkProbeModuleOne),
            moduleKey,
            1,
            "checkpoint-releaser",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeTypeDiscovery,
            blocker.Run);
        Task<ModuleStartupWorkBarrierResult?>? checkpoint = null;

        try
        {
            blocker.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            checkpoint = Task.Run(
                () => scheduler.ReachBarrier(
                    ModuleStartupWorkBarrier.BeforeTypeDiscovery,
                    () => checkpointEntered.TrySetResult()),
                TestContext.Current.CancellationToken);
            await checkpointEntered.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            completedBeforeCheckpoint.Task.IsCompleted.Should().BeTrue();

            blocker.Release();
            var result = await checkpoint.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            var completed = result!.WorkItems.Single(item => item.Name == "completed-before-checkpoint");
            var releaser = result.WorkItems.Single(item => item.Name == "checkpoint-releaser");

            result.WorkItems.Select(static item => item.WorkItemId)
                .Should().Equal(completed.WorkItemId, releaser.WorkItemId);
            result.PendingWorkItems.Should().ContainSingle()
                .Which.WorkItemId.Should().Be(releaser.WorkItemId);
            result.ReleasingWorkItemId.Should().Be(releaser.WorkItemId);
            result.PendingWorkItems[0].RemainingDuration.Should().BeGreaterThan(TimeSpan.Zero);

            profiler.AttachStartupWorkDiagnostics(scheduler);
            profiler.StopModuleSystem();
            var composition = profiler.GetCompositionPerformance();
            var completedPerformance = composition.StartupWorkItems.Single(item =>
                item.Name == "completed-before-checkpoint");
            var releaserPerformance = composition.StartupWorkItems.Single(item =>
                item.Name == "checkpoint-releaser");

            completedPerformance.WasPendingAtBarrier.Should().BeFalse();
            completedPerformance.IsBarrierReleaser.Should().BeFalse();
            releaserPerformance.WasPendingAtBarrier.Should().BeTrue();
            releaserPerformance.IsBarrierReleaser.Should().BeTrue();
            releaserPerformance.RemainingAtBarrierMs.Should().BeGreaterThan(0);
            composition.CriticalBarrier?.ReleasingWorkItemId.Should().Be(releaser.WorkItemId);
            composition.CriticalWorkItem?.WorkItemId.Should().Be(releaser.WorkItemId);
        }
        finally
        {
            blocker.Release();
            if (checkpoint is not null)
            {
                await ObserveCleanupCompletionAsync(checkpoint);
            }
        }
    }

    [Fact]
    public void Diagnostics_WhenRegistrationHasNoRuntimeSnapshot_ShouldPreserveItsCallbackSpans()
    {
        var profiler = new ModuleInitializationProfiler();
        var moduleKey = ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne));
        profiler.StartModuleSystem();
        profiler.StartModulePhase(
            typeof(StartupWorkProbeModuleOne),
            moduleKey,
            registrationOrder: 42,
            phase: ModulePhase.Describe);
        profiler.StopModulePhase(typeof(StartupWorkProbeModuleOne), ModulePhase.Describe);
        profiler.StopModuleSystem();

        var composition = profiler.GetCompositionPerformance();

        composition.ModulePhaseExecutions.Should().ContainSingle(execution =>
            execution.ModuleKey == moduleKey
            && execution.ModuleRegistrationOrder == 42
            && execution.Phase == ModulePhase.Describe);
    }

    [Fact]
    public void Diagnostics_WhenWorkIsRunningAndQueued_ShouldPublishLiveThenTerminalStates()
    {
        using var gate = new WorkGate(expectedEntrants: 1);
        var profiler = new ModuleInitializationProfiler();
        profiler.StartModuleSystem();
        var scheduler = new ModuleStartupWorkScheduler(maxConcurrency: 1);
        profiler.AttachStartupWorkDiagnostics(scheduler);
        var moduleKey = ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne));
        scheduler.Schedule(
            typeof(StartupWorkProbeModuleOne),
            moduleKey,
            1,
            "running-work",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion,
            gate.Run);
        scheduler.Schedule(
            typeof(StartupWorkProbeModuleOne),
            moduleKey,
            1,
            "queued-work",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion,
            static () => throw new InvalidOperationException("queued-work-failure"));

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            var live = profiler.GetCompositionPerformance().StartupWorkItems;
            live.Single(work => work.Name == "running-work").Status.Should().Be(ModuleStartupWorkStatus.Running);
            live.Single(work => work.Name == "queued-work").Status.Should().Be(ModuleStartupWorkStatus.Queued);
            live.Single(work => work.Name == "queued-work").StartedAtUtc.Should().BeNull();
            live.Single(work => work.Name == "queued-work").CompletedAtUtc.Should().BeNull();

            gate.Release();
            scheduler.ReachBarrier(ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion);
            profiler.StopModuleSystem();
            var terminal = profiler.GetCompositionPerformance().StartupWorkItems;
            terminal.Single(work => work.Name == "running-work").Status.Should().Be(ModuleStartupWorkStatus.Succeeded);
            terminal.Single(work => work.Name == "queued-work").Status.Should().Be(ModuleStartupWorkStatus.Failed);
            terminal.Single(work => work.Name == "queued-work").ErrorMessage.Should().Contain("queued-work-failure");
        }
        finally
        {
            gate.Release();
        }
    }

    [Fact]
    public void Dispose_WhenHostNeverStarted_ShouldDisposeHostOwnedMonicaApplication()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, static _ => { });
        });
        var application = ((IHostApplicationBuilder)builder).Properties.Values
            .OfType<global::Monica.Core.MonicaApplication>()
            .Should().ContainSingle().Subject;
        var host = builder.Build();

        host.Dispose();

        Action createLogger = () => application.CreateLogger<ModuleStartupWorkTests>();
        createLogger.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void AddMonica_WhenStartupWorkersStart_ShouldNotFlowTheCallersExecutionContext()
    {
        var ambient = new AsyncLocal<string?> { Value = "composition-caller" };
        string? observedAmbient = "work-not-run";
        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options => options.AddConfigureServicesWork(
                    "execution-context-probe",
                    () => observedAmbient = ambient.Value));
            });

            observedAmbient.Should().BeNull();
        }
        finally
        {
            ambient.Value = null;
        }
    }

    [Fact]
    public void AddMonica_WhenExecutionContextFlowIsAlreadySuppressed_ShouldStillRunStartupWork()
    {
        var workRan = false;
        var builder = Host.CreateApplicationBuilder();

        using (ExecutionContext.SuppressFlow())
        {
            builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options => options.AddConfigureServicesWork(
                    "suppressed-context-work",
                    () => workRan = true));
            });
        }

        workRan.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddMonica_WhenTerminalWorkBlocks_ShouldWaitExactlyOnceForGenericAndWebHosts(bool useWebHost)
    {
        using var gate = new WorkGate(expectedEntrants: 1);
        var postConfigureReached = NewSignal();
        var builder = CreateBuilder(useWebHost);
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureBuilderWork("terminal-work", gate.Run);
                    options.PostConfigureReached = () => postConfigureReached.TrySetResult();
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            await postConfigureReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            composition.IsCompleted.Should().BeFalse();
            gate.InvocationCount.Should().Be(1);

            gate.Release();
            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            gate.InvocationCount.Should().Be(1);
            gate.CompletedCount.Should().Be(1);
            await ExerciseHostBoundaryAsync(builder, useWebHost);
            gate.InvocationCount.Should().Be(1);
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenWorkIsDueBeforeTypeDiscovery_ShouldHoldThatCheckpoint()
    {
        using var gate = new WorkGate(expectedEntrants: 1);
        var discoveryReached = NewSignal();
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureServicesWork(
                        "before-business-types",
                        gate.Run,
                        ModuleStartupWorkBarrier.BeforeTypeDiscovery);
                    options.TypeDiscoveryReached = () => discoveryReached.TrySetResult();
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);

            discoveryReached.Task.IsCompleted.Should().BeFalse();
            composition.IsCompleted.Should().BeFalse();

            gate.Release();
            await discoveryReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenWorkIsDueBeforePostConfigureServices_ShouldAllowTypeDiscoveryButHoldPostConfigure()
    {
        using var gate = new WorkGate(expectedEntrants: 1);
        var discoveryReached = NewSignal();
        var postConfigureReached = NewSignal();
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureServicesWork(
                        "before-post-configure",
                        gate.Run,
                        ModuleStartupWorkBarrier.BeforePostConfigureServices);
                    options.TypeDiscoveryReached = () => discoveryReached.TrySetResult();
                    options.PostConfigureReached = () => postConfigureReached.TrySetResult();
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            await discoveryReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            postConfigureReached.Task.IsCompleted.Should().BeFalse();
            composition.IsCompleted.Should().BeFalse();

            gate.Release();
            await postConfigureReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenOneModuleSchedulesFourItemsWithLimitTwo_ShouldBoundWorkItemConcurrency()
    {
        using var gate = new WorkGate(expectedEntrants: 2);
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 2);
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureServicesWork("work-1", gate.Run);
                    options.AddConfigureServicesWork("work-2", gate.Run);
                    options.AddConfigureServicesWork("work-3", gate.Run);
                    options.AddConfigureServicesWork("work-4", gate.Run);
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);

            composition.IsCompleted.Should().BeFalse();
            gate.InvocationCount.Should().Be(2);
            gate.MaximumConcurrency.Should().Be(2);

            gate.Release();
            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            gate.InvocationCount.Should().Be(4);
            gate.CompletedCount.Should().Be(4);
            gate.MaximumConcurrency.Should().Be(2);
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenMultipleWorkItemsFail_ShouldDrainAndReportInModuleAndScheduleOrder()
    {
        using var gate = new WorkGate(expectedEntrants: 2);
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 2);
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureServicesWork(
                        "first-module-first-failure",
                        () => gate.Run(new InvalidOperationException("first-work-failure")));
                    options.AddConfigureServicesWork(
                        "first-module-second-failure",
                        () => gate.Run(new InvalidOperationException("second-work-failure")));
                });
                AddProbeTwo(monica, options =>
                {
                    options.AddConfigureServicesWork("second-module-success", gate.Run);
                    options.AddConfigureServicesWork(
                        "second-module-failure",
                        () => gate.Run(new InvalidOperationException("third-work-failure")));
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            composition.IsCompleted.Should().BeFalse();

            gate.Release();
            var exception = await Assert.ThrowsAsync<ModuleRegistrationException>(async () =>
            {
                await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            });

            gate.InvocationCount.Should().Be(4);
            gate.CompletedCount.Should().Be(4);
            exception.Message.Should().Contain("first-work-failure");
            exception.Message.Should().Contain("second-work-failure");
            exception.Message.Should().Contain("third-work-failure");
            IndexOf(exception.Message, "first-module-first-failure").Should()
                .BeLessThan(IndexOf(exception.Message, "first-module-second-failure"));
            IndexOf(exception.Message, "first-module-second-failure").Should()
                .BeLessThan(IndexOf(exception.Message, "second-module-failure"));
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenEarlyBarrierWorkFails_ShouldDrainLaterWorkWithoutCrossingTheBarrier()
    {
        using var gate = new WorkGate(expectedEntrants: 2);
        var discoveryReached = NewSignal();
        var publishedAfterFailure = false;
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 2);
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                AddProbeOne(monica, options =>
                {
                    options.AddConfigureServicesWork(
                        "early-failure",
                        () => gate.Run(new InvalidOperationException("early-barrier-failure")),
                        ModuleStartupWorkBarrier.BeforeTypeDiscovery);
                    options.ConfigureServicesWork.Add(new("later-success", gate.Run,
                        ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion, () => publishedAfterFailure = true));
                    options.TypeDiscoveryReached = () => discoveryReached.TrySetResult();
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            gate.Release();

            var exception = await Assert.ThrowsAsync<ModuleRegistrationException>(async () =>
            {
                await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            });

            exception.Message.Should().Contain("early-barrier-failure");
            publishedAfterFailure.Should().BeFalse();
            gate.InvocationCount.Should().Be(2);
            gate.CompletedCount.Should().Be(2);
            discoveryReached.Task.IsCompleted.Should().BeFalse();
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public void AddMonica_WhenAWorkNameIsDuplicated_ShouldRejectTheSecondSchedule()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options =>
            {
                options.AddConfigureServicesWork("duplicate-work", static () => { });
                options.AddConfigureServicesWork("duplicate-work", static () => { });
            });
        });

        compose.Should().Throw<InvalidOperationException>()
            .WithMessage("*already scheduled startup work named 'duplicate-work'*");
    }

    [Fact]
    public void AddMonica_WhenWorkAttemptsNestedScheduling_ShouldRejectOutsideTheSynchronousCallback()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.ScheduleNestedWork = true);
        });

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*can schedule startup work only while its synchronous ConfigureBuilder, " +
                         "ConfigureServices, DeclareTypeDiscovery, or PostConfigureServices callback is executing*");
    }

    [Fact]
    public async Task AddMonica_WhenWorkIsScheduledDuringTypeDiscovery_ShouldOverlapDiscoveryAndHoldPostConfigure()
    {
        using var gate = new WorkGate(expectedEntrants: 1);
        var discoveryReached = NewSignal();
        var postConfigureReached = NewSignal();
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Run(
            () => builder.AddMonica(monica =>
            {
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                monica.AddModuleSystem();
                AddProbeOne(monica, options =>
                {
                    options.AddTypeDiscoveryWork(
                        "discovery-work",
                        gate.Run,
                        ModuleStartupWorkBarrier.BeforePostConfigureServices);
                    options.TypeDiscoveryReached = () => discoveryReached.TrySetResult();
                    options.PostConfigureReached = () => postConfigureReached.TrySetResult();
                });
            }),
            TestContext.Current.CancellationToken);

        try
        {
            gate.WaitUntilExpectedEntrantsReached(HANG_GUARD, TestContext.Current.CancellationToken);
            await discoveryReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            composition.IsCompleted.Should().BeFalse();
            postConfigureReached.Task.IsCompleted.Should().BeFalse();

            gate.Release();
            await postConfigureReached.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            using var host = builder.Build();
            var work = host.Services.GetRequiredService<MonicaApplication>()
                .Profiling.GetCompositionPerformance()
                .StartupWorkItems.Should().ContainSingle(item => item.Name == "discovery-work").Subject;
            work.OriginPhase.Should().Be(ModulePhase.DeclareTypeDiscovery);
            work.Barrier.Should().Be(ModuleStartupWorkBarrier.BeforePostConfigureServices);
        }
        finally
        {
            gate.Release();
            await ObserveCleanupCompletionAsync(composition);
        }
    }

    [Fact]
    public async Task AddMonica_WhenTypeDiscoveryWorkHasCommits_ShouldCommitInRegistrationOrderBeforePostConfigure()
    {
        using var secondWorkerCompleted = new ManualResetEventSlim(initialState: false);
        var commits = new List<string>();
        var commitThreadIds = new List<int>();
        IReadOnlyList<string>? observedAtPostConfigure = null;
        var compositionThreadId = 0;
        var builder = Host.CreateApplicationBuilder();
        var composition = Task.Factory.StartNew(() =>
        {
            compositionThreadId = Environment.CurrentManagedThreadId;
            builder.AddMonica(monica =>
            {
                monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 2);
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
                monica.AddModuleSystem();
                AddProbeOne(monica, options =>
                {
                    options.AddTypeDiscoveryWork(
                        "first-commit",
                        secondWorkerCompleted.Wait,
                        () =>
                        {
                            commits.Add("first");
                            commitThreadIds.Add(Environment.CurrentManagedThreadId);
                        },
                        ModuleStartupWorkBarrier.BeforePostConfigureServices);
                    options.PostConfigureReached = () => observedAtPostConfigure = commits.ToArray();
                });
                AddProbeTwo(monica, options => options.AddTypeDiscoveryWork(
                    "second-commit",
                    secondWorkerCompleted.Set,
                    () =>
                    {
                        commits.Add("second");
                        commitThreadIds.Add(Environment.CurrentManagedThreadId);
                    },
                    ModuleStartupWorkBarrier.BeforePostConfigureServices));
            });
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            if (!secondWorkerCompleted.Wait(HANG_GUARD, TestContext.Current.CancellationToken))
            {
                throw new TimeoutException("The second type-discovery worker did not complete.");
            }

            await composition.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
        }
        finally
        {
            secondWorkerCompleted.Set();
            await ObserveCleanupCompletionAsync(composition);
        }

        commits.Should().Equal("first", "second");
        commitThreadIds.Should().OnlyContain(threadId => threadId == compositionThreadId);
        observedAtPostConfigure.Should().Equal("first", "second");

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();
        var compositionPerformance = application.Profiling.GetCompositionPerformance();
        var key = ModuleKey.FromModuleType(typeof(StartupWorkProbeModuleOne));
        var discoveryExecutions = compositionPerformance.ModulePhaseExecutions
            .Where(execution => execution.ModuleKey == key && execution.Phase == ModulePhase.DeclareTypeDiscovery)
            .OrderBy(static execution => execution.StartedOffsetMs)
            .ToArray();
        var checkpoint = compositionPerformance.StartupWorkBarriers.Single(item =>
            item.Barrier == ModuleStartupWorkBarrier.BeforePostConfigureServices);

        discoveryExecutions.Should().HaveCount(3);
        discoveryExecutions.Select(static execution => execution.Kind).Should().Equal(
            ModuleCallbackKind.Lifecycle,
            ModuleCallbackKind.TypeDiscoveryCommit,
            ModuleCallbackKind.StartupWorkCommit);
        checkpoint.ReleasedOffsetMs.Should().BeLessThanOrEqualTo(discoveryExecutions[^1].StartedOffsetMs);
    }

    [Fact]
    public void AddMonica_WhenOneDueWorkerFails_ShouldSkipEveryCommitAtThatCheckpoint()
    {
        var successfulCommitRan = false;
        var failedWorkerCommitRan = false;
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddTypeDiscoveryWork(
                "successful-worker",
                static () => { },
                () => successfulCommitRan = true,
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
            AddProbeTwo(monica, options => options.AddTypeDiscoveryWork(
                "failed-worker",
                static () => throw new InvalidOperationException("barrier-worker-failure"),
                () => failedWorkerCommitRan = true,
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
        });

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*barrier-worker-failure*");
        successfulCommitRan.Should().BeFalse();
        failedWorkerCommitRan.Should().BeFalse();
    }

    [Fact]
    public void AddMonica_WhenACommitFails_ShouldRecordTheErrorAndStopLaterCommits()
    {
        var laterCommitRan = false;
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddTypeDiscoveryWork(
                "failed-commit",
                static () => { },
                static () => throw new InvalidOperationException("serial-commit-failure"),
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
            AddProbeTwo(monica, options => options.AddTypeDiscoveryWork(
                "later-commit",
                static () => { },
                () => laterCommitRan = true,
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
        });

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*Error committing startup work 'failed-commit'*serial-commit-failure*");
        laterCommitRan.Should().BeFalse();
    }

    [Fact]
    public void AddMonica_WhenACommitAttemptsNestedScheduling_ShouldRejectTheCommit()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.ScheduleNestedWorkFromCommit = true);
        });

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*Error committing startup work 'outer-commit-work'*" +
                         "can schedule startup work only while its synchronous*callback is executing*");
    }

    [Fact]
    public void AddMonica_WhenTypeDiscoveryWorkTargetsThePassedBarrier_ShouldRejectTheBarrier()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddTypeDiscoveryWork(
                "late-discovery-work",
                static () => { },
                ModuleStartupWorkBarrier.BeforeTypeDiscovery));
        });

        var exception = compose.Should().Throw<Exception>().Which;
        exception.ToString().Should().Contain("startup work barrier BeforeTypeDiscovery has already passed");
    }

    [Fact]
    public void AddMonica_WhenTypeDiscoveryWorkFails_ShouldStopAtThePostConfigureBarrier()
    {
        var postConfigureReached = false;
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options =>
            {
                options.AddTypeDiscoveryWork(
                    "failed-discovery-work",
                    static () => throw new InvalidOperationException("discovery-work-failure"),
                    ModuleStartupWorkBarrier.BeforePostConfigureServices);
                options.PostConfigureReached = () => postConfigureReached = true;
            });
        });

        compose.Should().Throw<Exception>()
            .Which.ToString().Should().Contain("discovery-work-failure");
        postConfigureReached.Should().BeFalse();
    }

    [Fact]
    public void AddMonica_WhenCapturedCodeSchedulesFromAnotherThread_ShouldRejectTheThread()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.ScheduleFromCapturedThread = true);
        });

        compose.Should().Throw<InvalidOperationException>()
            .WithMessage("*can schedule startup work only while its synchronous ConfigureBuilder, " +
                         "ConfigureServices, DeclareTypeDiscovery, or PostConfigureServices callback is executing*");
    }

    [Fact]
    public void AddMonica_WhenWorkIsAnAsyncStateMachineAction_ShouldRejectBeforeInvocation()
    {
        var invocationCount = 0;
        Action asyncWork = async () =>
        {
            Interlocked.Increment(ref invocationCount);
            await Task.Yield();
        };
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddConfigureServicesWork("async-void-work", asyncWork));
        });

        var exception = compose.Should().Throw<ArgumentException>().Which;
        exception.Message.ToLowerInvariant().Should()
            .Contain("async")
            .And.Contain("startup work");
        invocationCount.Should().Be(0);
    }

    [Fact]
    public void AddMonica_WhenCommitIsAnAsyncStateMachineAction_ShouldRejectBeforeWorkerInvocation()
    {
        var workerInvocationCount = 0;
        var commitInvocationCount = 0;
        Action asyncCommit = async () =>
        {
            Interlocked.Increment(ref commitInvocationCount);
            await Task.Yield();
        };
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddTypeDiscoveryWork(
                "async-void-commit",
                () => Interlocked.Increment(ref workerInvocationCount),
                asyncCommit,
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
        });

        var exception = compose.Should().Throw<Exception>().Which;
        exception.ToString().ToLowerInvariant().Should()
            .Contain("async")
            .And.Contain("startup work commits");
        workerInvocationCount.Should().Be(0);
        commitInvocationCount.Should().Be(0);
    }

    [Fact]
    public void AddMonica_WhenPostConfigureSchedulesWorkForAPassedBarrier_ShouldRejectTheBarrier()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddPostConfigureWork(
                "late-early-work",
                static () => { },
                ModuleStartupWorkBarrier.BeforePostConfigureServices));
        });

        compose.Should().Throw<InvalidOperationException>()
            .WithMessage("*startup work barrier BeforePostConfigureServices has already passed*");
    }

    [Fact]
    public void AddMonica_WhenConcurrencyLimitIsInvalid_ShouldRejectBeforeInvokingWork()
    {
        var invocationCount = 0;
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
        {
            monica.ConfigureModuleSystem(options => options.MaxConcurrentStartupWorkItems = 0);
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            AddProbeOne(monica, options => options.AddConfigureServicesWork(
                "should-not-run",
                () => Interlocked.Increment(ref invocationCount)));
        });

        compose.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("MaxConcurrentStartupWorkItems");
        invocationCount.Should().Be(0);
    }

    private static IHostApplicationBuilder CreateBuilder(bool useWebHost)
    {
        if (!useWebHost)
        {
            return Host.CreateApplicationBuilder();
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        return builder;
    }

    private static async Task ExerciseHostBoundaryAsync(IHostApplicationBuilder builder, bool useWebHost)
    {
        if (useWebHost)
        {
            await using var app = ((WebApplicationBuilder)builder).Build();
            app.UseMonica();
            app.MapMonica();
            await app.StartAsync(TestContext.Current.CancellationToken);
            await app.StopAsync(TestContext.Current.CancellationToken);
            return;
        }

        using var host = ((HostApplicationBuilder)builder).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task ObserveCleanupCompletionAsync(Task cleanup)
    {
        try
        {
            await cleanup.WaitAsync(HANG_GUARD);
        }
        catch (Exception)
        {
            // Cleanup must neither hang nor replace the scenario's original failure.
        }
    }

    private static TaskCompletionSource NewSignal()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static int IndexOf(string value, string expected)
    {
        var index = value.IndexOf(expected, StringComparison.Ordinal);
        index.Should().BeGreaterThanOrEqualTo(0);
        return index;
    }

    private static void AddProbeOne(
        IMonicaBuilder builder,
        Action<StartupWorkProbeModuleOneOption> configure)
    {
        builder.AddModule<
            StartupWorkProbeModuleOne,
            StartupWorkProbeModuleOneOption>(configure);
    }

    private static void AddProbeTwo(
        IMonicaBuilder builder,
        Action<StartupWorkProbeModuleTwoOption> configure)
    {
        builder.AddModule<
            StartupWorkProbeModuleTwo,
            StartupWorkProbeModuleTwoOption>(configure);
    }

    private sealed class WorkGate(int expectedEntrants) : IDisposable
    {
        private readonly ManualResetEventSlim _expectedEntrantsReached = new(initialState: false);
        private readonly ManualResetEventSlim _release = new(initialState: false);
        private int _activeCount;
        private int _completedCount;
        private int _invocationCount;
        private int _maximumConcurrency;

        public int CompletedCount => Volatile.Read(ref _completedCount);

        public int InvocationCount => Volatile.Read(ref _invocationCount);

        public int MaximumConcurrency => Volatile.Read(ref _maximumConcurrency);

        public void WaitUntilExpectedEntrantsReached(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!_expectedEntrantsReached.Wait(timeout, cancellationToken))
            {
                throw new TimeoutException("The expected startup-work test gate entrants did not arrive.");
            }
        }

        public void Run()
        {
            Run(null);
        }

        public void Run(Exception? failure)
        {
            var active = Interlocked.Increment(ref _activeCount);
            UpdateMaximumConcurrency(active);
            var invocation = Interlocked.Increment(ref _invocationCount);
            if (invocation == expectedEntrants)
            {
                _expectedEntrantsReached.Set();
            }

            try
            {
                _release.Wait();
            }
            finally
            {
                Interlocked.Decrement(ref _activeCount);
                Interlocked.Increment(ref _completedCount);
            }

            if (failure is not null)
            {
                throw failure;
            }
        }

        public void Release()
        {
            _release.Set();
        }

        public void Dispose()
        {
            _release.Set();
            _expectedEntrantsReached.Dispose();
            _release.Dispose();
        }

        private void UpdateMaximumConcurrency(int candidate)
        {
            while (true)
            {
                var current = Volatile.Read(ref _maximumConcurrency);
                if (candidate <= current
                    || Interlocked.CompareExchange(ref _maximumConcurrency, candidate, current) == current)
                {
                    return;
                }
            }
        }
    }
}

internal sealed record StartupWorkTestPlan(
    string Name,
    Action Work,
    ModuleStartupWorkBarrier Barrier,
    Action? Commit = null);

internal abstract class StartupWorkProbeOption<TModule> : ModuleOptions<TModule>
    where TModule : IModule
{
    internal List<StartupWorkTestPlan> ConfigureBuilderWork { get; } = [];

    internal List<StartupWorkTestPlan> ConfigureServicesWork { get; } = [];

    internal List<StartupWorkTestPlan> TypeDiscoveryWork { get; } = [];

    internal List<StartupWorkTestPlan> PostConfigureWork { get; } = [];

    internal Action? TypeDiscoveryReached { get; set; }

    internal Action? PostConfigureReached { get; set; }

    internal bool ScheduleNestedWork { get; set; }

    internal bool ScheduleNestedWorkFromCommit { get; set; }

    internal bool ScheduleFromCapturedThread { get; set; }

    internal void AddConfigureBuilderWork(
        string name,
        Action work,
        ModuleStartupWorkBarrier barrier =
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion)
    {
        ConfigureBuilderWork.Add(new StartupWorkTestPlan(name, work, barrier));
    }

    internal void AddConfigureServicesWork(
        string name,
        Action work,
        ModuleStartupWorkBarrier barrier =
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion)
    {
        ConfigureServicesWork.Add(new StartupWorkTestPlan(name, work, barrier));
    }

    internal void AddPostConfigureWork(
        string name,
        Action work,
        ModuleStartupWorkBarrier barrier =
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion)
    {
        PostConfigureWork.Add(new StartupWorkTestPlan(name, work, barrier));
    }

    internal void AddTypeDiscoveryWork(
        string name,
        Action work,
        ModuleStartupWorkBarrier barrier =
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion)
    {
        TypeDiscoveryWork.Add(new StartupWorkTestPlan(name, work, barrier));
    }

    internal void AddTypeDiscoveryWork(
        string name,
        Action work,
        Action commit,
        ModuleStartupWorkBarrier barrier =
            ModuleStartupWorkBarrier.BeforeServiceRegistrationCompletion)
    {
        TypeDiscoveryWork.Add(new StartupWorkTestPlan(name, work, barrier, commit));
    }
}

internal abstract class StartupWorkProbeModule<TModule, TOption> : MonicaModule<TOption>
    where TModule : MonicaModule<TOption>, new()
    where TOption : StartupWorkProbeOption<TModule>, new()
{
    public override void ConfigureBuilder(ModuleBuilderContext<TOption> context)
    {
        Schedule(Option.ConfigureBuilderWork);
    }

    public override void ConfigureServices(ModuleContext<TOption> context)
    {
        Schedule(Option.ConfigureServicesWork);
        if (Option.ScheduleNestedWork)
        {
            ScheduleStartupWork(
                "outer-work",
                () => ScheduleStartupWork("nested-work", static () => { }));
        }

        if (Option.ScheduleNestedWorkFromCommit)
        {
            ScheduleStartupWork(
                "outer-commit-work",
                static () => { },
                () => ScheduleStartupWork("nested-commit-work", static () => { }),
                ModuleStartupWorkBarrier.BeforeTypeDiscovery);
        }

        if (Option.ScheduleFromCapturedThread)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    ScheduleStartupWork("captured-work", static () => { });
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            });
            thread.Start();
            thread.Join();
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }
    }

    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<TOption> discovery)
    {
        discovery.Match(TypeQuery.All, (_, _) =>
        {
            Schedule(Option.TypeDiscoveryWork);
            Option.TypeDiscoveryReached?.Invoke();
        });
    }

    public override void PostConfigureServices(ModuleContext<TOption> context)
    {
        Option.PostConfigureReached?.Invoke();
        Schedule(Option.PostConfigureWork);
    }

    private void Schedule(IEnumerable<StartupWorkTestPlan> plans)
    {
        foreach (var plan in plans)
        {
            if (plan.Commit is null)
            {
                ScheduleStartupWork(plan.Name, plan.Work, plan.Barrier);
                continue;
            }

            ScheduleStartupWork(plan.Name, plan.Work, plan.Commit, plan.Barrier);
        }
    }
}

internal sealed class StartupWorkProbeModuleOne
    : StartupWorkProbeModule<
        StartupWorkProbeModuleOne,
        StartupWorkProbeModuleOneOption>;

internal sealed class StartupWorkProbeModuleOneOption
    : StartupWorkProbeOption<StartupWorkProbeModuleOne>;

internal sealed class StartupWorkProbeModuleTwo
    : StartupWorkProbeModule<
        StartupWorkProbeModuleTwo,
        StartupWorkProbeModuleTwoOption>;

internal sealed class StartupWorkProbeModuleTwoOption
    : StartupWorkProbeOption<StartupWorkProbeModuleTwo>;
