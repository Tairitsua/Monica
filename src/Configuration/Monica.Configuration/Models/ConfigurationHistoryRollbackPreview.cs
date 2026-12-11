namespace Monica.Configuration.Models;

/// <summary>Current physical values and validation findings for the selected history rows.</summary>
public sealed record ConfigurationHistoryRollbackPreview
{
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public bool CanApply => Issues.Count == 0;
    /// <summary>Null means absent; a JSON null is represented by ConfigurationStoredValue.Null.</summary>
    public IReadOnlyDictionary<string, ConfigurationStoredValue?> CurrentValuesByHistoryId { get; init; } =
        new Dictionary<string, ConfigurationStoredValue?>(StringComparer.OrdinalIgnoreCase);
}
