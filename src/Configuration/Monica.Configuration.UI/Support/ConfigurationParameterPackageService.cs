using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;
using Monica.Core.Results;

namespace Monica.Configuration.UI.Support;

internal sealed class ConfigurationParameterPackageService(
    ConfigurationFacade facade, ConfigurationJsonDraftService drafts, IStringLocalizer<ConfigurationUIResource> text)
{
    public async Task<ConfigurationExportDocument> CreateExportAsync(ConfigurationExportRequest request,
        IProgress<ConfigurationPackageProgress>? progress = null)
    {
        var catalog = await facade.GetDefinitionCatalogAsync();
        if (catalog.IsFailure() || catalog.Data is null) throw new InvalidOperationException(catalog.Message);
        var definitions = catalog.Data.Definitions.Where(definition => definition.CanMutate &&
            (request.DefinitionKey is null || ConfigurationNodes.SameDefinition(definition.DefinitionKey, request.DefinitionKey))).ToArray();
        var exported = new List<ConfigurationExportDefinition>();
        foreach (var definition in definitions)
        {
            var result = await facade.GetDefinitionStateAsync(definition.DefinitionKey);
            if (result.IsFailure() || result.Data is null) throw new InvalidOperationException(result.Message);
            var state = result.Data;
            var value = state.TargetJson is null ? null : JsonNode.Parse(state.TargetJson);
            var redacted = new List<string>();
            if (!request.IncludeSensitive && value is not null)
                value = Redact(value, state.Definition.Root, LogicalPath.Root, redacted);

            exported.Add(new()
            {
                DefinitionKey = definition.DefinitionKey, DisplayName = definition.DisplayName, Category = definition.Category,
                TargetSourceKey = state.TargetSourceKey, Value = value, IsUnpersisted = state.TargetJson is null,
                RedactedPaths = redacted
            });
            progress?.Report(new()
            {
                Operation = ConfigurationPackageProgressOperation.Export, Stage = ConfigurationPackageProgressStage.ExportingDefinitions,
                CurrentDefinitionKey = definition.DefinitionKey, CurrentDefinitionDisplayName = definition.DisplayName,
                TotalProcessDefinitionCount = definitions.Length, ProcessedDefinitionCount = exported.Count,
                RedactedPathCount = exported.Sum(definition => definition.RedactedPaths.Count)
            });
        }
        return new()
        {
            ExportedAt = DateTimeOffset.UtcNow, ExportedBy = request.ExportedBy, SystemVersion = request.SystemVersion,
            EnvironmentName = request.EnvironmentName, IncludeSensitive = request.IncludeSensitive, Definitions = exported
        };
    }

    public async Task<ConfigurationImportReport> AnalyzeImportAsync(ConfigurationExportDocument document,
        string? fileName, IProgress<ConfigurationPackageProgress>? progress = null)
    {
        var diagnostics = new List<ConfigurationImportDiagnostic>();
        var report = new ConfigurationImportReport { Document = document, FileName = fileName };
        if (document.FormatVersion != ConfigurationExportDocument.CURRENT_FORMAT_VERSION)
            return report with { Diagnostics = [new() { Severity = ConfigurationImportDiagnosticSeverity.Error,
                Message = text["ImportExport:Diagnostics:FormatVersionMismatch", document.FormatVersion] }] };

        var catalog = await facade.GetDefinitionCatalogAsync();
        if (catalog.IsFailure() || catalog.Data is null) throw new InvalidOperationException(catalog.Message);
        var active = catalog.Data.Definitions.Where(definition => definition.CanMutate)
            .ToDictionary(definition => definition.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        var analyzed = new List<ConfigurationJsonDraftResult>();
        var processed = 0;
        foreach (var incoming in document.Definitions)
        {
            if (!active.ContainsKey(incoming.DefinitionKey))
                diagnostics.Add(new() { DefinitionKey = incoming.DefinitionKey, Severity = ConfigurationImportDiagnosticSeverity.Warning,
                    Message = text["ImportExport:Diagnostics:UnknownDefinition", incoming.DefinitionKey] });
            else
            {
                var state = await facade.GetDefinitionStateAsync(incoming.DefinitionKey);
                if (state.IsSuccess() && state.Data?.WriteTargetKind is not null)
                    analyzed.Add(drafts.AnalyzeImport(state.Data, incoming, document.IncludeSensitive));
                else diagnostics.Add(new() { DefinitionKey = incoming.DefinitionKey,
                    Severity = ConfigurationImportDiagnosticSeverity.Error, Message = state.Message ?? text["Common:States:Empty"] });
            }
            progress?.Report(new()
            {
                Operation = ConfigurationPackageProgressOperation.Import, Stage = ConfigurationPackageProgressStage.AnalyzingDefinitions,
                CurrentDefinitionKey = incoming.DefinitionKey, CurrentDefinitionDisplayName = incoming.DisplayName,
                TotalProcessDefinitionCount = document.Definitions.Count, ProcessedDefinitionCount = ++processed,
                ChangeCount = analyzed.Sum(draft => draft.Changes.Count),
                ValidationIssueCount = analyzed.Sum(draft => draft.ValidationIssues.Count), DiagnosticCount = diagnostics.Count
            });
        }
        return report with { Drafts = analyzed, Diagnostics = diagnostics };
    }

    private static JsonNode? Redact(JsonNode? value, ConfigurationNodeDefinition node, LogicalPath path, List<string> redacted)
    {
        if (node.IsSensitive || node.NodeKind is not ConfigurationNodeKind.Object && ConfigurationNodes.ContainsSensitiveValue(node))
        {
            redacted.Add(path.ToCanonicalString());
            return null;
        }
        if (value is JsonObject obj && node.NodeKind == ConfigurationNodeKind.Object)
        {
            foreach (var child in node.Children)
            {
                if (!obj.TryGetPropertyValue(child.Name, out var before)) continue;
                var after = Redact(before, child, path.Append(new PropertySegment(child.Name)), redacted);
                if (!ReferenceEquals(before, after)) obj[child.Name] = after;
            }
        }
        return value;
    }
}
