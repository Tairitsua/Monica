namespace Monica.DevOps.Git.Models;

/// <summary>The kind of admitted operation retained by the host's Git runtime.</summary>
public enum GitHistoryOperation
{
    /// <summary>Synchronizes a working copy from its remote.</summary>
    Sync,
    /// <summary>Removes the local working copy without changing its registration.</summary>
    DeleteLocal
}

/// <summary>The observed outcome of a Git runtime operation.</summary>
public enum GitHistoryOutcome
{
    /// <summary>A completed synchronization advanced or established the local commit.</summary>
    Updated,
    /// <summary>A completed synchronization left the same commit checked out.</summary>
    UpToDate,
    /// <summary>The operation failed at its reported stage.</summary>
    Failed,
    /// <summary>The admitted operation is still active.</summary>
    Syncing,
    /// <summary>The delete-local operation left the local path absent.</summary>
    Deleted
}

/// <summary>Safe evidence for one admitted Git operation in this host runtime.</summary>
/// <param name="Id">Opaque operation identity assigned at admission.</param>
/// <param name="RepositoryId">Configured repository identity.</param>
/// <param name="Operation">The action admitted by the repository service.</param>
/// <param name="Trigger">The trigger for synchronization. Local deletion has no sync trigger.</param>
/// <param name="StartedAtUtc">When working-copy access was admitted, after waiting for its slot.</param>
/// <param name="CompletedAtUtc">When the work finished, or null while active.</param>
/// <param name="DurationMilliseconds">Elapsed operation time, excluding the wait for its slot and event publication.</param>
/// <param name="Outcome">The observed operation outcome.</param>
/// <param name="Branch">Known target or working-copy branch, if available.</param>
/// <param name="PreviousCommit">Observed commit before the operation, if a working copy existed.</param>
/// <param name="CurrentCommit">Observed commit after the operation, if available.</param>
/// <param name="ReplacedDirtyWorktree">Whether a completed synchronization replaced local changes.</param>
/// <param name="FailedStage">The known stage that failed, if any.</param>
/// <param name="Message">Result or failure evidence redacted before retention.</param>
/// <param name="LocalPathExisted">Whether the local directory existed before deletion. Null for synchronization.</param>
public sealed record GitSyncHistoryEntry(
    Guid Id,
    string RepositoryId,
    GitHistoryOperation Operation,
    GitSyncTrigger? Trigger,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    double? DurationMilliseconds,
    GitHistoryOutcome Outcome,
    string? Branch,
    string? PreviousCommit,
    string? CurrentCommit,
    bool ReplacedDirtyWorktree,
    string? FailedStage,
    string? Message,
    bool? LocalPathExisted = null)
{
    /// <summary>Gets the completion timestamp for a finished operation and admission time for an active one.</summary>
    public DateTimeOffset ActivityAtUtc => CompletedAtUtc ?? StartedAtUtc;
}

/// <summary>A detached read of the serving Git runtime's bounded history, ordered newest first.</summary>
/// <param name="HostStartedAtUtc">When the serving Git runtime began collecting operations.</param>
/// <param name="ObservedAtUtc">When this snapshot was taken.</param>
/// <param name="EvictedThroughUtc">Latest known eviction boundary. Earlier activity can be incomplete when set.</param>
/// <param name="Entries">All active operations and the retained completed operations across configured repositories.</param>
public sealed record GitSyncHistorySnapshot(
    DateTimeOffset HostStartedAtUtc,
    DateTimeOffset ObservedAtUtc,
    DateTimeOffset? EvictedThroughUtc,
    IReadOnlyList<GitSyncHistoryEntry> Entries);
