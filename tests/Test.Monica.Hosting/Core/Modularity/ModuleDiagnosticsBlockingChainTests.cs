using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Core.Modularity.Services.Support;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

[Collection(BlockingConcurrencyCollection.Name)]
public sealed class ModuleDiagnosticsBlockingChainTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task GetSnapshot_WhenMultipleItemsBlockOneBarrier_ShouldPreserveEveryCausalSegmentAndReleaser()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddAuthorization(auth => auth.For(ModuleSystemPermissions.View).AllowAnonymous());
            monica.AddModuleSystem();
            monica.AddModule<DiagnosticsProviderModule, DiagnosticsProviderModuleOption>();
        });
        using var host = builder.Build();
        var application = host.Services.GetRequiredService<global::Monica.Core.MonicaApplication>();
        var profiler = application.Profiling;
        profiler.Clear();
        profiler.StartModuleSystem();
        using var firstGate = new BarrierWorkGate();
        using var secondGate = new BarrierWorkGate();
        var scheduler = new ModuleStartupWorkScheduler(maxConcurrency: 1);
        profiler.AttachStartupWorkDiagnostics(scheduler);
        var barrierEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var moduleKey = ModuleKey.FromModuleType(typeof(DiagnosticsProviderModule));
        scheduler.Schedule(
            typeof(DiagnosticsProviderModule),
            moduleKey,
            registrationOrder: 1,
            "first-blocker",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeTypeDiscovery,
            firstGate.Run);
        scheduler.Schedule(
            typeof(DiagnosticsProviderModule),
            moduleKey,
            registrationOrder: 1,
            "barrier-releaser",
            ModulePhase.ConfigureServices,
            ModuleStartupWorkBarrier.BeforeTypeDiscovery,
            secondGate.Run,
            result =>
            {
                profiler.StartModulePhase(typeof(DiagnosticsProviderModule), moduleKey, 1,
                    ModulePhase.ConfigureServices, ModuleCallbackKind.StartupWorkCommit, result.WorkItemId);
                profiler.StopModulePhase(typeof(DiagnosticsProviderModule), ModulePhase.ConfigureServices);
            });
        Task<ModuleStartupWorkBarrierResult?>? barrierTask = null;

        try
        {
            firstGate.WaitUntilEntered(HANG_GUARD, TestContext.Current.CancellationToken);
            barrierTask = Task.Run(
                () => scheduler.ReachBarrier(
                    ModuleStartupWorkBarrier.BeforeTypeDiscovery,
                    () => barrierEntered.TrySetResult()),
                TestContext.Current.CancellationToken);
            await barrierEntered.Task.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);

            firstGate.Release();
            // The single slot guarantees that the queued item starts only after the first completion is published.
            secondGate.WaitUntilEntered(HANG_GUARD, TestContext.Current.CancellationToken);
            secondGate.Release();
            var barrier = await barrierTask.WaitAsync(HANG_GUARD, TestContext.Current.CancellationToken);
            var firstResult = barrier!.WorkItems.Single(work => work.Name == "first-blocker");
            var releasingWork = barrier.WorkItems.Single(work => work.Name == "barrier-releaser");

            profiler.RecordMilestone(ModuleCompositionMilestone.ServiceRegistrationCompleted);
            profiler.RecordMilestone(ModuleCompositionMilestone.CompositionCompleted);
            profiler.StopModuleSystem();

            using var diagnosticsScope = host.Services.CreateScope();
            var snapshotResult = await diagnosticsScope.ServiceProvider.GetRequiredService<ModuleDiagnosticsFacade>().GetSnapshotAsync();
            snapshotResult.Data.Should().NotBeNull();
            var snapshot = snapshotResult.Data!;
            var firstSegment = snapshot.BlockingChain.Single(segment =>
                segment.WorkItemId == firstResult.WorkItemId);
            var releasingSegment = snapshot.BlockingChain.Single(segment =>
                segment.WorkItemId == releasingWork.WorkItemId);

            snapshot.IsFinal.Should().BeTrue();
            snapshot.BlockingChain.Should().HaveCount(2);
            snapshot.BlockingChain.Should().OnlyContain(segment =>
                segment.Barrier == ModuleStartupWorkBarrier.BeforeTypeDiscovery
                && segment.ModuleKey == moduleKey
                && segment.BlockingDurationMs > 0
                && snapshot.TraceSpans.Any(span =>
                    span.SpanId == segment.BarrierSpanId
                    && span.Kind == ModuleDiagnosticsTraceSpanKind.StartupBarrier)
                && snapshot.TraceSpans.Any(span =>
                    span.SpanId == segment.WorkSpanId
                    && span.Kind == ModuleDiagnosticsTraceSpanKind.StartupWork
                    && span.WorkItemId == segment.WorkItemId));
            firstSegment.IsBarrierReleaser.Should().BeFalse();
            firstSegment.CommitSpanId.Should().BeNull();
            firstSegment.CommitDurationMs.Should().Be(0);
            releasingSegment.IsBarrierReleaser.Should().BeTrue();
            releasingSegment.BlockingDurationMs.Should().BeGreaterThanOrEqualTo(
                firstSegment.BlockingDurationMs);
            releasingSegment.CommitSpanId.Should().NotBeNull();
            var commitSpan = snapshot.TraceSpans.Single(span => span.SpanId == releasingSegment.CommitSpanId);
            commitSpan.Kind.Should().Be(ModuleDiagnosticsTraceSpanKind.ModuleCallback);
            commitSpan.CallbackKind.Should().Be(ModuleCallbackKind.StartupWorkCommit);
            commitSpan.WorkItemId.Should().Be(releasingSegment.WorkItemId);
            releasingSegment.CommitDurationMs.Should().Be(commitSpan.DurationMs);
            snapshot.BlockingChain.Should().ContainSingle(static segment => segment.IsBarrierReleaser);
        }
        finally
        {
            firstGate.Release();
            secondGate.Release();
            if (barrierTask is not null && !barrierTask.IsCompleted)
            {
                try
                {
                    await barrierTask.WaitAsync(HANG_GUARD, CancellationToken.None);
                }
                catch
                {
                    // Cleanup must not replace the scenario's original failure.
                }
            }
        }
    }

    private sealed class BarrierWorkGate : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new(initialState: false);
        private readonly ManualResetEventSlim _release = new(initialState: false);

        internal void WaitUntilEntered(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!_entered.Wait(timeout, cancellationToken))
            {
                throw new TimeoutException("The blocking-chain work did not start.");
            }
        }

        internal void Run()
        {
            _entered.Set();
            _release.Wait();
        }

        internal void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _entered.Dispose();
            _release.Dispose();
        }
    }
}
