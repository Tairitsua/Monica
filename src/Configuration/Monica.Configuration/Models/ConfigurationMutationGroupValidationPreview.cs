namespace Monica.Configuration.Models;

/// <summary>Single-pass validation findings for a proposed group.</summary>
public sealed record ConfigurationMutationGroupValidationPreview
{
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    /// <summary>Highest declared impact of the proposed writes, or null for an invalid or empty plan.</summary>
    public ConfigurationChangeImpact? Impact { get; init; }
    public bool CanApply => Issues.Count == 0;
}
