using Monica.Core.Results;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Profiling.MemoryDiagnostics.Models;

namespace Monica.Profiling.UIMemoryAnalysis.State;

internal sealed class MemoryAnalysisPageState(MemoryDiagnosticsFacade diagnostics)
{
    public MemorySnapshot? Snapshot { get; private set; }

    public Result? Failure { get; private set; }

    public void Refresh()
    {
        var read = diagnostics.GetCurrentSnapshot();
        if (read.IsFailure())
        {
            Failure = read.WithoutData();
            return;
        }

        Snapshot = read.Data;
        Failure = null;
    }
}
