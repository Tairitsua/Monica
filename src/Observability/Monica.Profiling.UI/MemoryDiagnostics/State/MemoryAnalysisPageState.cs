using Monica.Core.Results;
using Monica.Profiling.MemoryDiagnostics.Models;

namespace Monica.Profiling.UI.MemoryDiagnostics.State;

internal sealed class MemoryAnalysisPageState(Func<Task<Result<MemorySnapshot>>> capture)
{
    public MemorySnapshot? Snapshot { get; private set; }
    public MemorySnapshot? Baseline { get; private set; }
    public Result? Failure { get; private set; }

    public async Task<bool> RefreshAsync()
    {
        var read = await capture();
        if (read.IsFailure())
        {
            Failure = read.WithoutData();
            return false;
        }

        Baseline ??= Snapshot;
        Snapshot = read.Data;
        Failure = null;
        return true;
    }

    public void PinBaseline() => Baseline = Snapshot;

    public void ClearBaseline() => Baseline = null;
}
