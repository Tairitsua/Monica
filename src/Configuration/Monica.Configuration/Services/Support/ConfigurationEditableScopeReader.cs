using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Projection;
using Monica.Core.Configuration;

namespace Monica.Configuration.Services.Support;

/// <summary>Pairs a frozen provider view with the persistence generations it actually represents.</summary>
internal sealed class ConfigurationEditableScopeReader(
    ConfigurationRuntimeContext context, IConfigurationSourceInspector inspector,
    IConfigurationEffectiveValueStore store, IConfigurationJsonFileSourceWriter writer,
    ConfigurationObjectMaterializer materializer, MonicaConfigurationProviderAccessor accessor,
    ConfigurationRuntimeSnapshotLock runtimeLock)
{
    public Task<ConfigurationEditableScopeSnapshot> ReadAsync(ConfigurationDefinition definition, LogicalPath scope,
        string? readOnlyReason, CancellationToken token) => runtimeLock.ExecuteAsync(async ct =>
    {
        if (definition.Kind != ConfigurationKind.Managed)
            throw new InvalidOperationException("Only managed definitions have editable scopes.");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var result = await TryReadAsync(definition, scope, readOnlyReason, ct);
            if (result is not null) return result;
        }
        throw new ConfigurationConcurrencyConflictException(
            "The loaded configuration and its persisted sources differ. Reload the configuration and reopen the editor.");
    }, token);

    private async Task<ConfigurationEditableScopeSnapshot?> TryReadAsync(ConfigurationDefinition definition,
        LogicalPath scope, string? readOnlyReason, CancellationToken ct)
    {
        var document = await store.GetAsync(definition.DefinitionKey, ct);
        var local = definition.Origin == ConfigurationDefinitionOrigin.LocalScan;
        var files = new Dictionary<string, ConfigurationJsonFilePhysicalValuesSnapshot>(StringComparer.OrdinalIgnoreCase);
        var root = context.Root;
        if (local && root is null) throw new InvalidOperationException("The host configuration root is unavailable.");
        var reload = root?.GetReloadToken();
        var frozen = local ? ConfigurationSnapshot.Capture(root!) : null;
        var descriptors = local ? inspector.GetSources() : [];
        if (reload?.HasChanged == true) return null;
        var sources = frozen?.Contributions.Select(provider => GetDescriptor(provider, descriptors, readOnlyReason)).ToArray() ?? [];
        var monicaLoaded = accessor.Provider?.GetLoadedVersion(definition.DefinitionKey) ?? 0;
        var unpersisted = accessor.Provider?.IsUnpersisted(definition.DefinitionKey) == true;
        if (local && monicaLoaded != (document?.Version ?? 0)) return null;

        if (frozen is not null)
        {
            foreach (var (index, loaded) in frozen.Contributions.Index())
            {
                var source = sources[index];
                if (source.Kind == ConfigurationSourceKind.MonicaEffectiveStore && document is not null)
                {
                    var stored = AsProvider(materializer.Project(definition, document.Json));
                    if (ConfigurationProviderFingerprint.CaptureContributionFingerprint(stored, definition.SectionPath) !=
                        ConfigurationProviderFingerprint.CaptureContributionFingerprint(loaded, definition.SectionPath)) return null;
                }
                if (source.Kind != ConfigurationSourceKind.JsonFile || source.PhysicalPath is null) continue;
                var physical = await writer.ReadPhysicalValuesAsync(source, [string.Empty, definition.SectionPath], ct);
                using var json = JsonDocument.Parse(physical.Values[string.Empty]!.Json);
                var persisted = AsProvider(ConfigurationValueProjectionFactory.CreateDocument(json.RootElement));
                if (!ConfigurationProviderFingerprint.MatchesFile(persisted, loaded, definition.SectionPath)) return null;
                files[source.SourceKey] = physical with { Values = new Dictionary<string, ConfigurationStoredValue?>
                    { [definition.SectionPath] = physical.Values[definition.SectionPath] } };
            }
        }
        var effectiveJson = frozen is null
            ? document?.Json ?? throw new InvalidOperationException("The published definition has no effective document.")
            : materializer.ReadConfigurationJson(definition, frozen);
        var nodes = new List<ScopeNode>();
        CollectNodes(definition.Root, LogicalPath.Root, definition.SectionPath, JsonNode.Parse(effectiveJson), true, nodes, frozen);
        var selected = nodes.Where(node => ConfigurationEditableScopeSnapshot.IsWithin(node.Path, scope)).ToArray();
        if (selected.Length == 0 || !selected[0].Path.Equals(scope))
            throw new InvalidOperationException("The selected scope is absent from the configuration definition.");
        var chains = frozen is null ? selected.Select(node => new ConfigurationSourceChain
            { DefinitionKey = definition.DefinitionKey, LogicalPath = node.Path, ConfigurationPath = node.ConfigurationPath }).ToArray()
            : ConfigurationSourceInspector.GetSnapshotChains(definition, frozen, sources,
                selected.Select(node => (node.Path, node.ConfigurationPath)).ToArray());
        var values = selected.Select((node, index) =>
        {
            var stored = node.Present ? ConfigurationStoredValue.FromJson(node.Json?.ToJsonString() ?? "null") : null;
            var chain = chains[index];
            var source = chain.Values.FirstOrDefault(value => value.IsEffective)?.Source;
            var scalar = node.Schema.NodeKind == ConfigurationNodeKind.Scalar;
            return new ConfigurationEditableScopeValue(new ConfigurationEffectiveValue
            {
                DefinitionKey = definition.DefinitionKey, LogicalPath = node.Path, ConfigurationPath = node.ConfigurationPath,
                SnapshotValue = stored, DisplayValue = ConfigurationEffectiveStateReader.ToDisplayValue(stored, node.Schema),
                IsSensitive = ConfigurationSchemaNavigator.IsSensitivePath(definition.Root, node.Path),
                Version = unpersisted ? null : document?.Version, IsUnpersisted = unpersisted,
                EffectiveSource = scalar ? source : null
            }, chain) { SourceChainRevision = ConfigurationSourceChainRevision.Compute(chain) };
        }).ToArray();
        foreach (var source in sources.Where(source => files.ContainsKey(source.SourceKey)))
            if (await writer.GetRevisionAsync(source, ct) != files[source.SourceKey].Revision) return null;
        if (reload?.HasChanged == true || (await store.GetAsync(definition.DefinitionKey, ct))?.Version != document?.Version)
            return null;
        return new() { Definition = definition, Values = values, FileSources = files, PersistedDocument = document };
    }

    private static IConfigurationProvider AsProvider(ConfigurationValueProjection projection)
    {
        var provider = new ConfigurationValueProjectionSource(projection).Build(new ConfigurationBuilder());
        provider.Load();
        return provider;
    }

    private static ConfigurationSourceDescriptor GetDescriptor(ConfigurationProviderSnapshot provider,
        IReadOnlyList<ConfigurationSourceDescriptor> sources, string? readOnlyReason)
    {
        var origin = provider.Origin;
        if (int.TryParse(origin.ProviderPath, CultureInfo.InvariantCulture, out var index))
        {
            var source = sources[index];
            return source.Kind == ConfigurationSourceKind.MonicaEffectiveStore && readOnlyReason is not null
                ? source with { IsWritable = false, ReadOnlyReason = readOnlyReason } : source;
        }
        return new ConfigurationSourceDescriptor
        {
            SourceKey = $"chained:{origin.ProviderPath}", PriorityIndex = origin.PriorityIndex,
            ProviderType = origin.ProviderType.Name, DisplayName = origin.SourcePath ?? origin.ProviderType.Name,
            Kind = typeof(JsonConfigurationProvider).IsAssignableFrom(origin.ProviderType) ? ConfigurationSourceKind.JsonFile
                : ConfigurationSourceKind.Unsupported,
            PhysicalPath = origin.PhysicalPath, IsWritable = false, ReadOnlyReason = "Chained inputs are read-only."
        };
    }

    private sealed record ScopeNode(ConfigurationNodeDefinition Schema, LogicalPath Path,
        string ConfigurationPath, JsonNode? Json, bool Present);

    private static void CollectNodes(ConfigurationNodeDefinition schema, LogicalPath path, string physical,
        JsonNode? json, bool present, List<ScopeNode> result, ConfigurationSnapshot? frozen)
    {
        result.Add(new(schema, path, physical, json, present));
        if (schema.NodeKind == ConfigurationNodeKind.Object && json is JsonObject obj)
        {
            foreach (var child in schema.Children)
            {
                var pair = obj.FirstOrDefault(item => string.Equals(item.Key, child.Name, StringComparison.OrdinalIgnoreCase));
                CollectNodes(child, path.Append(new PropertySegment(child.Name)), Join(physical, child.Name),
                    pair.Value, pair.Key is not null, result, frozen);
            }
        }
        else if (schema.DictionaryTemplate is { } dictionary && json is JsonObject map)
        {
            foreach (var (key, value) in map)
                CollectNodes(dictionary.ValueTemplate, path.Append(new DictionaryKeySegment(key)), Join(physical, key),
                    value, true, result, frozen);
        }
        else if (schema.ListTemplate is { } list && json is JsonArray items)
        {
            var keys = frozen?.GetSection(physical).GetChildren().Select(section => section.Key).ToArray();
            for (var index = 0; index < items.Count; index++)
            {
                var value = items[index];
                var key = list.ItemKeyPropertyName is { } name && value is JsonObject item
                    ? item.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;
                ConfigurationPathSegment segment = key is JsonValue ? new ListItemKeySegment(key.ToString()) : new ListIndexSegment(index);
                CollectNodes(list.ItemTemplate, path.Append(segment), Join(physical, keys?[index] ?? index.ToString(CultureInfo.InvariantCulture)),
                    value, true, result, frozen);
            }
        }
    }

    private static string Join(string parent, string key) => parent.Length == 0 ? key : $"{parent}:{key}";
}
