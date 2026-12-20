using Monica.Configuration.Models;
using Monica.Core.Results;

namespace Monica.Configuration.Abstractions;

/// <summary>
/// Scoped, authorized access to immutable recovery points. Registered only by UseSnapshots.
/// A snapshot records raw targets, including absence, independently of runtime overrides.
/// </summary>
public interface IConfigurationSnapshots
{
    /// <summary>Whether host policy protects the newest snapshot from deletion.</summary>
    bool ProtectLatest { get; }

    /// <summary>Captures the configured scope with a reason and the current authenticated identity. Requires Edit.</summary>
    Task<Result<ConfigurationSnapshotSummary>> CaptureAsync(string reason, CancellationToken cancellationToken = default);

    /// <summary>Lists up to 500 snapshots, newest first. Use beforeId for exclusive pagination.</summary>
    Task<Result<IReadOnlyList<ConfigurationSnapshotSummary>>> ListAsync(DateTimeOffset? from = null,
        DateTimeOffset? to = null, string? definitionKey = null, int limit = 100, long? beforeId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads a snapshot. Raw documents require ViewSensitive in addition to View.</summary>
    Task<Result<ConfigurationSnapshotDetail>> GetAsync(long snapshotId, CancellationToken cancellationToken = default);

    /// <summary>Compares two snapshots, omitting raw values for callers without ViewSensitive.</summary>
    Task<Result<ConfigurationSnapshotComparison>> CompareAsync(long originId, long targetId,
        CancellationToken cancellationToken = default);

    /// <summary>Resolves active targets and validates the proposed changes. Preview does not lock targets.</summary>
    Task<Result<ConfigurationSnapshotRestorePreview>> PreviewRestoreAsync(long snapshotId,
        CancellationToken cancellationToken = default);

    /// <summary>Revalidates against current target revisions and records a new audited change. Inspect skipped keys and outcomes.</summary>
    Task<Result<ConfigurationSnapshotRestoreResult>> RestoreAsync(ConfigurationSnapshotRestoreRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Removes one saved snapshot. Requires Purge and autonomous mode. History and active values are unaffected.</summary>
    Task<Result> DeleteAsync(long snapshotId, CancellationToken cancellationToken = default);
}
