using Monica.Configuration.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Models;

/// <summary>Staged edits and diagnostics produced while preparing a JSON scope for review.</summary>
public sealed record ConfigurationJsonDraftResult
{
    public required string DefinitionKey { get; init; }
    public required string DefinitionDisplayName { get; init; }
    public required LogicalPath ScopePath { get; init; }
    public IReadOnlyList<PendingChange> Changes { get; init; } = [];
    public IReadOnlyList<ConfigurationValidationIssue> ValidationIssues { get; init; } = [];
    public IReadOnlyList<ConfigurationImportDiagnostic> Diagnostics { get; init; } = [];
    public bool HasState => Changes.Count > 0 || ValidationIssues.Count > 0;
}

public sealed record ConfigurationImportReport
{
    public string? FileName { get; init; }
    public ConfigurationExportDocument? Document { get; init; }
    public IReadOnlyList<ConfigurationJsonDraftResult> Drafts { get; init; } = [];
    public IReadOnlyList<ConfigurationImportDiagnostic> Diagnostics { get; init; } = [];
    public IReadOnlyList<PendingChange> Changes => Drafts.SelectMany(draft => draft.Changes).ToArray();
    public IReadOnlyList<ConfigurationValidationIssue> ValidationIssues => Drafts.SelectMany(draft => draft.ValidationIssues).ToArray();
    public IReadOnlyList<ConfigurationImportDiagnostic> AllDiagnostics => Diagnostics.Concat(Drafts.SelectMany(draft => draft.Diagnostics)).ToArray();
    public bool HasState => Drafts.Any(draft => draft.HasState);
}

public sealed record ConfigurationExportRequest
{
    public string? DefinitionKey { get; init; }
    public bool IncludeSensitive { get; init; }
    public string? ExportedBy { get; init; }
    public string? SystemVersion { get; init; }
    public string? EnvironmentName { get; init; }
}

public sealed record ConfigurationImportDiagnostic
{
    public ConfigurationImportDiagnosticSeverity Severity { get; init; }
    public string? DefinitionKey { get; init; }
    public LogicalPath? LogicalPath { get; init; }
    public required string Message { get; init; }
}

public enum ConfigurationImportDiagnosticSeverity
{
    Info,
    Warning,
    Error
}
