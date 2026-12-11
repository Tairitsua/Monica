using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;

namespace Monica.Configuration.UI.Support;

/// <summary>Creates target-only edits from JSON. The runtime owns schema and object validation.</summary>
internal sealed class ConfigurationJsonDraftService(IStringLocalizer<ConfigurationUIResource> text)
{
    public ConfigurationJsonDraftResult Analyze(ConfigurationDefinitionState state, ConfigurationNodeDefinition scope, string json)
    {
        var result = Empty(state, scope);
        using var document = Parse(json, out var error);
        if (document is null)
        {
            return result with { ValidationIssues = [new()
            {
                DefinitionKey = state.Definition.DefinitionKey, LogicalPath = scope.RelativePath,
                Code = ConfigurationValidationIssueCode.InvalidType, Message = error!
            }] };
        }

        var original = ConfigurationNodes.ReadTarget(state, scope.RelativePath);
        try
        {
            var before = new ConfigurationDraftValue(original is not null, original is null ? null : JsonNode.Parse(original.Json));
            var after = new ConfigurationDraftValue(true, JsonNode.Parse(json));
            return result with { Changes = ConfigurationComplexDraftDiff.Compare(scope, before, after)
                .Select(patch => FromPatch(state, patch)).ToArray() };
        }
        catch (ArgumentException)
        {
            // JsonNode cannot represent duplicate object members. Keep their raw JSON for the runtime validator.
            return result with { Changes = [ConfigurationNodes.CreateChange(state, scope, scope.RelativePath,
                ConfigurationMutationKind.Set, ConfigurationStoredValue.FromJson(json), original)] };
        }
    }

    public ConfigurationJsonDraftResult AnalyzeImport(ConfigurationDefinitionState state, ConfigurationExportDefinition incoming, bool includeSensitive)
    {
        var result = Empty(state, state.Definition.Root);
        if (incoming.IsUnpersisted)
            return result with { Changes = state.TargetJson is null || !includeSensitive && ConfigurationNodes.ContainsSensitiveValue(state.Definition.Root)
                ? [] : [ConfigurationNodes.CreateChange(state, state.Definition.Root, LogicalPath.Root,
                    ConfigurationMutationKind.Remove, ConfigurationStoredValue.Null, ConfigurationStoredValue.FromJson(state.TargetJson))] };

        var changes = new List<PendingChange>();
        var skipped = new List<ConfigurationImportDiagnostic>();
        var redacted = incoming.RedactedPaths.ToHashSet(StringComparer.Ordinal);
        Visit(state.Definition.Root, LogicalPath.Root, incoming.Value);
        return result with { Changes = changes, Diagnostics = skipped };

        void Visit(ConfigurationNodeDefinition schema, LogicalPath path, JsonNode? node)
        {
            if (redacted.Contains(path.ToCanonicalString()) || !includeSensitive &&
                (schema.IsSensitive || schema.NodeKind is not ConfigurationNodeKind.Object && ConfigurationNodes.ContainsSensitiveValue(schema)))
            {
                skipped.Add(new() { DefinitionKey = state.Definition.DefinitionKey, LogicalPath = path,
                    Severity = ConfigurationImportDiagnosticSeverity.Info, Message = text["ImportExport:Diagnostics:SkippedSensitivePath", path] });
                return;
            }

            if (schema.NodeKind == ConfigurationNodeKind.Object && node is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    var child = schema.Children.FirstOrDefault(child => string.Equals(child.Name, key, StringComparison.OrdinalIgnoreCase));
                    if (child is not null)
                        Visit(child, path.Append(new PropertySegment(child.Name)), value);
                    else
                    {
                        var unknown = path.Append(new PropertySegment(key));
                        changes.Add(ConfigurationNodes.CreateChange(state, schema, unknown, ConfigurationMutationKind.Set,
                            ConfigurationStoredValue.FromJson(value?.ToJsonString() ?? "null"), null));
                    }
                }
                return;
            }

            var old = ConfigurationNodes.ReadTarget(state, path);
            var json = node?.ToJsonString() ?? "null";
            if (old is not null && JsonNode.DeepEquals(JsonNode.Parse(old.Json), node)) return;
            changes.Add(ConfigurationNodes.CreateChange(state, schema, path, ConfigurationMutationKind.Set,
                ConfigurationStoredValue.FromJson(json), old));
        }
    }

    internal static PendingChange FromPatch(ConfigurationDefinitionState state, ConfigurationComplexDraftPatch patch) =>
        ConfigurationNodes.CreateChange(state, patch.Schema, patch.Path, patch.Kind,
            ConfigurationStoredValue.FromJson(patch.After.Json?.ToJsonString() ?? "null"),
            patch.Before.Exists ? ConfigurationStoredValue.FromJson(patch.Before.Json?.ToJsonString() ?? "null") : null);

    private static ConfigurationJsonDraftResult Empty(ConfigurationDefinitionState state, ConfigurationNodeDefinition scope) => new()
    {
        DefinitionKey = state.Definition.DefinitionKey, DefinitionDisplayName = state.Definition.DisplayName, ScopePath = scope.RelativePath
    };

    private JsonDocument? Parse(string json, out string? error)
    {
        try { error = null; return JsonDocument.Parse(json); }
        catch (JsonException exception) { error = text["ImportExport:Diagnostics:InvalidJson", exception.Message]; return null; }
    }
}
