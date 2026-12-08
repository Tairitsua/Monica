using AwesomeAssertions;
using Monica.Core.Results;
using Monica.Profiling.MemoryDiagnostics.Models;
using Monica.Profiling.UI.UIMemoryAnalysis.State;
using Xunit;

namespace Test.Monica.Profiling.UIMemoryAnalysis.State;

public sealed class MemoryAnalysisPageStateTests
{
    [Fact]
    public void Refresh_WhenAReadFails_ShouldKeepTheSuccessfulSnapshotAndComparison()
    {
        var initial = new MemorySnapshot { WorkingSetBytes = 100 };
        var refreshed = new MemorySnapshot { WorkingSetBytes = 120 };
        var later = new MemorySnapshot { WorkingSetBytes = 130 };
        var afterClear = new MemorySnapshot { WorkingSetBytes = 140 };
        var failure = Result.Failure<MemorySnapshot>("Capture unavailable", ResultStatus.InternalError);
        var readings = new Queue<Result<MemorySnapshot>>(
            [failure, Result.Success(initial), Result.Success(refreshed), failure, Result.Success(later), Result.Success(afterClear)]);
        var state = new MemoryAnalysisPageState(readings.Dequeue);

        state.Refresh().Should().BeFalse();
        state.Snapshot.Should().BeNull();
        state.Refresh().Should().BeTrue();
        state.Baseline.Should().BeNull();

        state.Refresh().Should().BeTrue();
        state.Baseline.Should().BeSameAs(initial);
        state.Refresh().Should().BeFalse();
        state.Failure!.Status.Should().Be(ResultStatus.InternalError);
        state.Snapshot.Should().BeSameAs(refreshed);
        state.Baseline.Should().BeSameAs(initial);

        state.PinBaseline();
        state.Baseline.Should().BeSameAs(refreshed);
        state.Refresh().Should().BeTrue();
        state.Snapshot.Should().BeSameAs(later);
        state.Failure.Should().BeNull();
        state.Baseline.Should().BeSameAs(refreshed);

        state.ClearBaseline();
        state.Baseline.Should().BeNull();
        state.Refresh().Should().BeTrue();
        state.Baseline.Should().BeSameAs(later);
    }
}
