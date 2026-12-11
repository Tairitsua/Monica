namespace Monica.Configuration.Models;

/// <summary>Structured findings produced by instance or candidate validation.</summary>
public sealed record ConfigurationValidationReport
{
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; init; } = [];
    public bool IsValid => Issues.Count == 0;
    public int IssueCount => Issues.Count;
}

/// <summary>A stable validation category suitable for localization by callers.</summary>
public enum ConfigurationValidationIssueCode
{
    Required,
    Range,
    Regex,
    MinLength,
    MaxLength,
    AllowedValues,
    InvalidType,
    UnknownProperty,
    DuplicateProperty,
    DuplicateItem,
    InvalidKey,
    ObjectRule,
    InvalidPath
}

/// <summary>Constraint arguments associated with an issue code.</summary>
public sealed record ConfigurationValidationIssueParameters
{
    public object? Min { get; init; }
    public object? Max { get; init; }
    public int? Length { get; init; }
    public string? Pattern { get; init; }
    public IReadOnlyList<string>? AllowedValues { get; init; }
    public string? PropertyName { get; init; }
    public string? ExpectedType { get; init; }
}

/// <summary>A validation finding retaining its original path, constraint and English or developer-provided message.</summary>
public sealed record ConfigurationValidationIssue
{
    public string? DefinitionKey { get; init; }
    public required LogicalPath LogicalPath { get; init; }
    /// <summary>All member locations returned by a multi-member object rule.</summary>
    public IReadOnlyList<LogicalPath> LogicalPaths { get; init; } = [];
    public required ConfigurationValidationIssueCode Code { get; init; }
    /// <summary>Rule arguments suitable for programmatic localization.</summary>
    public ConfigurationValidationIssueParameters Parameters { get; init; } = new();
    public required string Message { get; init; }
}
