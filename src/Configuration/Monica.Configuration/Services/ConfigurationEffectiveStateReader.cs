using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Abstractions.Internal;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

internal sealed class ConfigurationEffectiveStateReader(
    ConfigurationTargetReader targets,
    ConfigurationEffectiveValueSeedFactory seedFactory,
    ConfigurationEffectiveValueDocumentEditor editor,
    IConfigurationSourceInspector sourceInspector)
{
    internal async Task<ConfigurationEffectiveValue> ReadValueAsync(ConfigurationDefinition definition, LogicalPath path, CancellationToken ct)
    {
        if (definition.Kind == ConfigurationKind.Startup)
            return sourceInspector.GetSourceChain(definition, path).StartupActualValue!;
        var target = (await targets.ReadAsync([definition], ct))[definition.DefinitionKey];
        var json = LocalJson(definition) ?? ProjectTarget(target) ?? "{}";
        var node = ConfigurationSchemaNavigator.ResolveNode(definition.Root, path);
        return Value(target, editor.ReadValue(definition, json, path), path, node, node?.NodeKind == ConfigurationNodeKind.Scalar
            ? sourceInspector.GetSourceChain(definition, path).Values.FirstOrDefault(value => value.IsEffective) : null);
    }

    internal async Task<ConfigurationDefinitionState> ReadDefinitionAsync(ConfigurationDefinition definition, CancellationToken ct) =>
        (await ReadDefinitionsAsync([definition], ct))[0];

    internal async Task<IReadOnlyList<ConfigurationDefinitionState>> ReadDefinitionsAsync(IReadOnlyList<ConfigurationDefinition> definitions, CancellationToken ct)
    {
        var managed = definitions.Where(definition => definition.Kind == ConfigurationKind.Managed).ToArray();
        var documents = await targets.ReadAsync(managed, ct);
        return definitions.Select(definition => definition.Kind == ConfigurationKind.Startup
            ? ReadStartupDefinition(definition) : Materialize(documents[definition.DefinitionKey])).ToArray();
    }

    private ConfigurationDefinitionState Materialize(ConfigurationTargetDocument target)
    {
        var definition = target.Definition;
        var nodes = EnumerateNodes(definition.Root).Skip(1).ToArray();
        var localJson = LocalJson(definition);
        var targetJson = ProjectTarget(target);
        var root = JsonNode.Parse(localJson ?? targetJson ?? "{}");
        var sources = localJson is null ? null : sourceInspector.GetSourceChains(definition,
                nodes.Where(node => node.NodeKind == ConfigurationNodeKind.Scalar).Select(node => node.RelativePath).ToArray())
            .ToDictionary(chain => chain.LogicalPath, chain => chain.Values.FirstOrDefault(value => value.IsEffective));
        return new()
        {
            Definition = definition, IsUnpersisted = target.RawJson is null, EffectiveValueVersion = target.Version,
            WriteTargetKind = target.Kind, TargetSourceKey = target.SourceKey, TargetRevision = target.Revision,
            TargetJson = targetJson,
            EffectiveValues = nodes.Select(node => Value(target,
                ConfigurationEffectiveValueDocumentEditor.ReadNode(definition, root, node.RelativePath),
                node.RelativePath, node, sources?.GetValueOrDefault(node.RelativePath))).ToArray()
        };
    }

    private string? LocalJson(ConfigurationDefinition definition) =>
        definition.Origin == ConfigurationDefinitionOrigin.LocalScan ? seedFactory.CreateEffectiveJson(definition) : null;

    private static string? ProjectTarget(ConfigurationTargetDocument target) =>
        target.RawJson is null ? null : ConfigurationObjectMaterializer.ProjectJson(target.Definition, target.RawJson);

    private static ConfigurationEffectiveValue Value(ConfigurationTargetDocument target, ConfigurationStoredValue? value, LogicalPath path,
        ConfigurationNodeDefinition? node, ConfigurationSourceValue? runtimeSource)
    {
        var definition = target.Definition;
        return new()
        {
            DefinitionKey = definition.DefinitionKey, LogicalPath = path,
            ConfigurationPath = node?.ConfigurationPath ?? string.Join(':', new[] { definition.SectionPath }.Concat(path.Segments.Select(segment => segment.Value))),
            SnapshotValue = value, DisplayValue = ToDisplayValue(value, node),
            IsSensitive = ConfigurationSchemaNavigator.IsSensitivePath(definition.Root, path),
            IsUnpersisted = target.RawJson is null, Version = target.Version, EffectiveSource = runtimeSource?.Source
        };
    }
    private ConfigurationDefinitionState ReadStartupDefinition(ConfigurationDefinition definition)
    {
        var paths = EnumerateNodes(definition.Root).Select(node => node.RelativePath).ToArray();
        var chains = sourceInspector.GetSourceChains(definition, paths);
        return new ConfigurationDefinitionState
        {
            Definition = definition,
            StartupCandidate = chains[0].StartupActualValue?.StartupCandidate,
            StartupStatus = chains[0].StartupActualValue?.StartupStatus,
            EffectiveValues = chains.Skip(1).Select(chain => chain.StartupActualValue
                ?? throw new InvalidOperationException("Startup configuration diagnostics are unavailable.")).ToArray()
        };
    }

    internal static string? ToDisplayValue(ConfigurationStoredValue? storedValue, ConfigurationNodeDefinition? node)
    {
        if (storedValue is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(storedValue.Json);
            if (document.RootElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return null;
            }

            if (node?.NodeKind == ConfigurationNodeKind.Scalar)
            {
                var displayValue = document.RootElement.ValueKind == JsonValueKind.String
                    ? document.RootElement.GetString()
                    : document.RootElement.GetRawText();
                return node.IsRegexPatternText
                    ? ConfigurationRegexTextCodec.NormalizePattern(displayValue)
                    : displayValue;
            }

            if (node is not null)
            {
                var normalized = ConfigurationRegexTextCodec.NormalizeJsonNode(
                    node,
                    JsonNode.Parse(document.RootElement.GetRawText()));
                return normalized?.ToJsonString(ConfigurationPersistedJsonOptions.ReadableValue)
                       ?? JsonSerializer.Serialize(document.RootElement, ConfigurationPersistedJsonOptions.ReadableValue);
            }

            return JsonSerializer.Serialize(document.RootElement, ConfigurationPersistedJsonOptions.ReadableValue);
        }
        catch (JsonException)
        {
            return storedValue.Json;
        }
    }

    private static IEnumerable<ConfigurationNodeDefinition> EnumerateNodes(ConfigurationNodeDefinition node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in EnumerateNodes(child))
            {
                yield return descendant;
            }
        }
    }
}
