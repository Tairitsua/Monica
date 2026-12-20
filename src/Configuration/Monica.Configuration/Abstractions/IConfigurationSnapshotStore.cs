using Monica.Configuration.Models;

namespace Monica.Configuration.Abstractions;

/// <summary>
/// Optional persistence capability of a configuration store. Contains raw documents and is for trusted
/// infrastructure only. Applications use the scoped <see cref="IConfigurationSnapshots"/> instead.
/// </summary>
public interface IConfigurationSnapshotStore
{
    /// <summary>
    /// Atomically commits one Store mutation and a snapshot of its selected documents. Resolve the raw
    /// document for every supplied key inside the commit, including unchanged and absent documents.
    /// A failure must leave neither a mutation nor a snapshot.
    /// </summary>
    Task<ConfigurationMutationBatchCommitResult> CommitWithSnapshotAsync(
        ConfigurationMutationBatchCommitRequest request, ConfigurationSnapshotWrite snapshot, CancellationToken cancellationToken);

    /// <summary>Reads the selected Store documents and saves a snapshot in one transaction without writing an audit group.</summary>
    Task<ConfigurationSnapshotDetail> CaptureStoreSnapshotAsync(ConfigurationSnapshotWrite scope, CancellationToken cancellationToken);

    /// <summary>Persists already observed documents, assigning a unique, increasing store-local ID.</summary>
    Task<ConfigurationSnapshotDetail> AppendSnapshotAsync(ConfigurationSnapshotWrite request, CancellationToken cancellationToken);

    /// <summary>Returns newest first, optionally restricted to snapshots older than an exclusive ID.</summary>
    Task<IReadOnlyList<ConfigurationSnapshotSummary>> ListSnapshotsAsync(DateTimeOffset? from, DateTimeOffset? to,
        string? definitionKey, int limit, CancellationToken cancellationToken, long? beforeId = null);

    /// <summary>Returns all captured raw documents, or null if the snapshot does not exist.</summary>
    Task<ConfigurationSnapshotDetail?> GetSnapshotAsync(long snapshotId, CancellationToken cancellationToken);

    /// <summary>Returns the snapshot associated with a committed change, if retained.</summary>
    Task<ConfigurationSnapshotDetail?> GetSnapshotByMutationGroupAsync(string mutationGroupId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a saved snapshot without changing live values or history. When protectLatest is set,
    /// check the newest ID within the delete operation. Never reuse deleted IDs.
    /// </summary>
    Task DeleteSnapshotAsync(long snapshotId, CancellationToken cancellationToken, bool protectLatest = false);
}
