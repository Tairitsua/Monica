using Monica.Core.Execution.Facades;
using Monica.Core.Execution.Models;
using Monica.Core.Results;
using Monica.Core.UI.ExecutionPipeline.Models;

namespace Monica.Core.UI.ExecutionPipeline.State;

/// <summary>
/// Retains the last successful execution-pipeline capture and the time of a failed refresh.
/// </summary>
public sealed class ExecutionPipelinePageState(ExecutionPipelineCatalogFacade catalogFacade)
{
    /// <summary>
    /// Gets the latest host-local execution-pipeline catalog snapshot.
    /// </summary>
    public ExecutionPipelineCatalogSnapshot? Snapshot => View?.Snapshot;

    internal ExecutionPipelineView? View { get; private set; }

    internal DateTimeOffset? FailedAt { get; private set; }

    /// <summary>
    /// Gets whether the page is currently loading a snapshot.
    /// </summary>
    public bool IsLoading { get; private set; }

    /// <summary>
    /// Gets the last refresh error. The previous successful snapshot remains available when a refresh fails.
    /// </summary>
    public string? LoadError { get; private set; }

    /// <summary>
    /// Refreshes the catalog snapshot while preserving the previous snapshot if loading fails.
    /// </summary>
    /// <returns><see langword="true"/> when the snapshot was refreshed successfully.</returns>
    public async Task<bool> RefreshAsync()
    {
        if (IsLoading)
        {
            return false;
        }

        IsLoading = true;

        var result = await catalogFacade.GetSnapshotAsync();
        var error = result.WithoutData();
        var snapshot = result.Data;
        if (result.IsFailure() || snapshot is null)
        {
            IsLoading = false;
            LoadError = error.Message ?? "The execution pipeline snapshot was unavailable.";
            FailedAt = DateTimeOffset.UtcNow;
            return false;
        }

        View = new ExecutionPipelineView(snapshot, Snapshot);
        IsLoading = false;
        LoadError = null;
        FailedAt = null;
        return true;
    }
}
