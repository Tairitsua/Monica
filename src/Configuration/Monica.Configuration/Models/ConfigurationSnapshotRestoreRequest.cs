namespace Monica.Configuration.Models;

/// <summary>
/// Requests applying a previously reviewed snapshot rollback plan.
/// </summary>
public sealed record ConfigurationSnapshotRestoreRequest
{
    /// <summary>Reviewed document revisions, including unchanged rows and absent keys (zero).</summary>
    public required IReadOnlyDictionary<string, long> ExpectedVersions { get; init; }
    /// <summary>
    /// Gets the configuration snapshot to restore.
    /// </summary>
    public required long SnapshotId { get; init; }

    /// <summary>
    /// Gets the optional operator-facing label recorded with the rollback mutation group.
    /// </summary>
    /// <remarks>
    /// Leading and trailing whitespace is ignored. The service uses its default English label when this value is
    /// null, empty, or consists only of whitespace.
    /// </remarks>
    public string? Label { get; init; }

    /// <summary>
    /// Gets the optional operator reason recorded with the rollback mutation group.
    /// </summary>
    public string? Reason { get; init; }
}
