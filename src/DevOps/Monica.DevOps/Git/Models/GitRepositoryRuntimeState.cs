namespace Monica.DevOps.Git.Models;

/// <summary>
/// Mutable runtime state for a configured repository.
/// </summary>
internal sealed class GitRepositoryRuntimeState
{
    private readonly object _syncRoot = new();

    private GitRepositorySyncState State { get; set; } = GitRepositorySyncState.NotReady;

    private string? ResolvedBranch { get; set; }

    private string? CurrentCommit { get; set; }

    private DateTimeOffset? LastSyncAtUtc { get; set; }

    private string? LastError { get; set; }

    private string? LastSyncMessage { get; set; }

    private string? ProgressStage { get; set; }

    private double? ProgressPercent { get; set; }

    private long WorkingDirectorySizeBytes { get; set; }

    private bool IsDirty { get; set; }

    private bool IsAvailable { get; set; }

    public GitRepositoryRuntimeSnapshot Capture()
    {
        lock (_syncRoot)
        {
            return new GitRepositoryRuntimeSnapshot(
                State,
                ResolvedBranch,
                CurrentCommit,
                ProgressStage,
                ProgressPercent,
                LastSyncAtUtc,
                LastSyncMessage,
                LastError,
                IsDirty,
                IsAvailable,
                WorkingDirectorySizeBytes);
        }
    }

    public void BeginSync(bool isAvailable)
    {
        lock (_syncRoot)
        {
            State = GitRepositorySyncState.Syncing;
            LastError = null;
            LastSyncMessage = null;
            ProgressStage = GitRepositoryProgressStages.Preparing;
            ProgressPercent = null;
            IsAvailable = isAvailable;
        }
    }

    public void BeginDeletion()
    {
        lock (_syncRoot)
        {
            State = GitRepositorySyncState.Syncing;
            ProgressStage = GitRepositoryProgressStages.Deleting;
            ProgressPercent = null;
            LastError = null;
            LastSyncMessage = null;
        }
    }

    public void CompleteDeletion(string deleteMessage)
    {
        lock (_syncRoot)
        {
            State = GitRepositorySyncState.NotReady;
            IsAvailable = false;
            IsDirty = false;
            CurrentCommit = null;
            ResolvedBranch = null;
            LastError = null;
            LastSyncMessage = deleteMessage;
            ProgressStage = null;
            ProgressPercent = null;
            WorkingDirectorySizeBytes = 0;
        }
    }

    public void CompleteSync(
        string? currentCommit,
        bool isDirty,
        string targetBranchName,
        string syncMessage,
        DateTimeOffset syncedAtUtc)
    {
        lock (_syncRoot)
        {
            State = GitRepositorySyncState.Ready;
            IsAvailable = true;
            IsDirty = isDirty;
            CurrentCommit = currentCommit;
            LastSyncAtUtc = syncedAtUtc;
            ResolvedBranch = targetBranchName;
            LastSyncMessage = syncMessage;
            LastError = null;
            ProgressStage = null;
            ProgressPercent = null;
        }
    }

    public void MarkFailed(string errorMessage)
    {
        lock (_syncRoot)
        {
            State = GitRepositorySyncState.Failed;
            LastError = errorMessage;
            LastSyncMessage = errorMessage;
            ProgressStage = null;
            ProgressPercent = null;
        }
    }

    public void UpdateOperationProgress(string progressStage, double? progressPercent)
    {
        lock (_syncRoot)
        {
            ProgressStage = progressStage;
            ProgressPercent = progressPercent;
        }
    }

    public bool TryRefreshWhileSyncing(bool isAvailable, long sizeBytes)
    {
        lock (_syncRoot)
        {
            if (State != GitRepositorySyncState.Syncing) return false;
            IsAvailable = isAvailable;
            WorkingDirectorySizeBytes = sizeBytes;
            return true;
        }
    }

    public void MarkNotReadyFromDisk()
    {
        lock (_syncRoot)
        {
            if (State == GitRepositorySyncState.Syncing)
            {
                return;
            }

            State = GitRepositorySyncState.NotReady;
            IsAvailable = false;
            IsDirty = false;
            CurrentCommit = null;
            ResolvedBranch = null;
            ProgressStage = null;
            ProgressPercent = null;
            WorkingDirectorySizeBytes = 0;
        }
    }

    public void RefreshFromRepository(string? resolvedBranch, string? currentCommit, bool isDirty, long sizeBytes)
    {
        lock (_syncRoot)
        {
            if (State == GitRepositorySyncState.Syncing)
            {
                return;
            }

            if (State == GitRepositorySyncState.NotReady)
            {
                State = GitRepositorySyncState.Ready;
            }

            IsAvailable = true;
            IsDirty = isDirty;
            CurrentCommit = currentCommit;
            ResolvedBranch = resolvedBranch;
            ProgressStage = null;
            ProgressPercent = null;
            WorkingDirectorySizeBytes = sizeBytes;
        }
    }
}

internal readonly record struct GitRepositoryRuntimeSnapshot(
    GitRepositorySyncState State,
    string? ResolvedBranch,
    string? CurrentCommit,
    string? ProgressStage,
    double? ProgressPercent,
    DateTimeOffset? LastSyncAtUtc,
    string? LastSyncMessage,
    string? LastError,
    bool IsDirty,
    bool IsAvailable,
    long WorkingDirectorySizeBytes);
