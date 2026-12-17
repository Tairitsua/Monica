using Monica.Core.DependencyInjection.Facades;
using Monica.Core.Results;
using Monica.Core.UI.UIDependencyInjection.Models;

namespace Monica.Core.UI.UIDependencyInjection.State;

internal sealed class DependencyInjectionPageSession(DependencyInjectionDiagnosticsFacade facade)
{
    private bool _initialized;

    public DependencyInjectionWorkbenchSnapshot? Snapshot { get; private set; }
    public bool Busy { get; private set; }
    public bool Failed { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }

    public Task InitializeAsync() => _initialized ? Task.CompletedTask : RefreshAsync();

    public async Task RefreshAsync()
    {
        if (Busy)
        {
            return;
        }

        _initialized = true;
        Busy = true;
        try
        {
            var result = await facade.GetSnapshotAsync();
            Failed = result.IsFailure() || result.Data is null;
            if (!Failed && result.Data is { } snapshot)
            {
                if (!ReferenceEquals(Snapshot?.Raw, snapshot))
                {
                    Snapshot = new(snapshot);
                }
                ReadAt = DateTimeOffset.UtcNow;
            }
        }
        finally
        {
            Busy = false;
        }
    }
}
