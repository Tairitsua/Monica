namespace Monica.Configuration.Models;

/// <summary>
/// Identifies one mutation unit in the deterministic newest-first history ordering.
/// </summary>
public sealed record ConfigurationHistoryCursor
{
    /// <summary>
    /// Gets the newest modification time within the mutation unit.
    /// </summary>
    public required DateTimeOffset ModifiedTime { get; init; }
    /// <summary>Stable group identity for equal timestamps.</summary>
    public required string GroupId { get; init; }

    /// <summary>
    /// Validates that the cursor identifies a supported, concrete mutation unit.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown when the group identity is invalid.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(GroupId))
        {
            throw new ArgumentException("The history continuation cursor requires a group identity.", nameof(GroupId));
        }
    }
}
