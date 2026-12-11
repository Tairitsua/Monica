namespace Monica.Configuration.Models;

/// <summary>Single-pass validation findings for a proposed group.</summary>
public sealed record ConfigurationMutationGroupValidationPreview
{
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public bool CanApply => Issues.Count == 0;
}
