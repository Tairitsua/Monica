namespace Monica.Configuration.Models;

/// <summary>Current physical values and validation findings for the selected history rows.</summary>
public sealed record ConfigurationHistoryRollbackPreview
{
    /// <summary>Reviewed document revisions, including unchanged rows and absent keys (zero).</summary>
    public IReadOnlyDictionary<string, long> ExpectedVersions { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    /// <summary>Highest declared impact of the proposed writes, or null for an invalid or empty plan.</summary>
    public ConfigurationChangeImpact? Impact { get; init; }
    public bool CanApply => Issues.Count == 0;
    /// <summary>Null means absent; a JSON null is represented by ConfigurationStoredValue.Null.</summary>
    public IReadOnlyDictionary<string, ConfigurationStoredValue?> CurrentValuesByHistoryId { get; init; } =
        new Dictionary<string, ConfigurationStoredValue?>(StringComparer.OrdinalIgnoreCase);
}
