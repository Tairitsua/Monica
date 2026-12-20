using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.Projection;
using Monica.Core.Configuration;

namespace Monica.Configuration.Services.Support;

/// <summary>Resolves a definition's sole physical target and reads raw documents in batches.</summary>
internal sealed class ConfigurationTargetReader(IServiceProvider services, ConfigurationRuntimeContext runtime)
{
    internal const string STORE_SOURCE_KEY = "monica:effective";

    internal bool IsStoreTarget(ConfigurationDefinition definition) =>
        ManagedJsonConfigurationSourceRegistry.Resolve(runtime.Configuration, definition) is null;

    internal async Task<IReadOnlyDictionary<string, ConfigurationTargetDocument>> ReadAsync(
        IReadOnlyList<ConfigurationDefinition> definitions, CancellationToken ct)
    {
        var targets = definitions.Select(definition => (Definition: definition,
            Source: ManagedJsonConfigurationSourceRegistry.Resolve(runtime.Configuration, definition))).ToArray();
        var results = new Dictionary<string, ConfigurationTargetDocument>(StringComparer.OrdinalIgnoreCase);
        var storeDefinitions = targets.Where(target => target.Source is null).Select(target => target.Definition).ToArray();
        if (storeDefinitions.Length > 0)
        {
            var docs = await services.GetRequiredService<IConfigurationStore>().GetManyAsync(
                storeDefinitions.Select(definition => definition.DefinitionKey).ToArray(), ct);
            foreach (var (definition, document) in storeDefinitions.Zip(docs))
                results[definition.DefinitionKey] = new(definition, document?.Json, document?.Version, null, null);
        }
        foreach (var group in targets.Where(target => target.Source is not null).GroupBy(target => target.Source!.SourceKey, StringComparer.OrdinalIgnoreCase))
        {
            var source = group.First().Source!;
            var file = await ConfigurationJsonFileSourceWriter.ReadAsync(source, ct);
            foreach (var target in group)
                results[target.Definition.DefinitionKey] = new(target.Definition,
                    ConfigurationJsonFileSourceWriter.ReadSection(file.Root, target.Definition.SectionPath), null, file.Revision, source, file.Root);
        }
        return results;
    }

    internal ConfigurationSnapshot CaptureRuntime() => ConfigurationSnapshot.Capture(runtime.Root!);

    internal static IConfigurationRoot CreateCandidate(ConfigurationTargetDocument target, string? rawJson, ConfigurationSnapshot snapshot)
    {
        var builder = new ConfigurationBuilder();
        var section = target.Definition.SectionPath;
        bool IsSection(string key) => string.Equals(key, section, StringComparison.OrdinalIgnoreCase)
            || key.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase);
        var replaced = false;
        foreach (var contribution in snapshot.Contributions)
        {
            var match = target.Source is null
                ? contribution.Origin.ProviderType == typeof(MonicaConfigurationProvider)
                : string.Equals(contribution.Origin.PhysicalPath, target.Source.PhysicalPath, StringComparison.OrdinalIgnoreCase);
            if (!match)
            {
                builder.Add(new ConfigurationValueProjectionSource(new(contribution.Values, contribution.Shapes)));
                continue;
            }
            replaced = true;
            if (target.FileRoot is not null)
            {
                builder.Add(new ConfigurationValueProjectionSource(ProjectFileCandidate(target, rawJson)));
                continue;
            }
            var values = contribution.Values.Where(pair => !IsSection(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var shapes = contribution.Shapes.Where(pair => !IsSection(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var projection = ProjectTarget(target.Definition, rawJson, target.Source is null);
            foreach (var (key, value) in projection.Values) values[key] = value;
            foreach (var (key, shape) in projection.Shapes) shapes[key] = shape;
            builder.Add(new ConfigurationValueProjectionSource(new(values, shapes)));
        }
        if (!replaced)
            builder.Add(new ConfigurationValueProjectionSource(target.FileRoot is null
                ? ProjectTarget(target.Definition, rawJson, store: true) : ProjectFileCandidate(target, rawJson)));
        return builder.Build();
    }

    private static ConfigurationValueProjection ProjectFileCandidate(ConfigurationTargetDocument target, string? rawJson)
    {
        var root = (JsonObject)target.FileRoot!.DeepClone();
        ConfigurationJsonFileSourceWriter.SetSection(root, target.Definition.SectionPath, rawJson);
        using var document = JsonDocument.Parse(root.ToJsonString());
        return ConfigurationValueProjectionFactory.Create(string.Empty, document.RootElement);
    }

    internal static ConfigurationValueProjection ProjectTarget(ConfigurationDefinition definition, string? rawJson, bool store)
    {
        if (rawJson is not null)
        {
            using var document = JsonDocument.Parse(ConfigurationObjectMaterializer.ProjectJson(definition, rawJson));
            // A store document is an overlay. An empty root supplies no values, so omitted properties inherit inputs/defaults.
            if (!store || document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Any())
                return ConfigurationValueProjectionFactory.Create(definition.SectionPath, document.RootElement);
        }
        return new(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, ConfigurationValueShape>(StringComparer.OrdinalIgnoreCase));
    }
}

internal sealed record ConfigurationTargetDocument(ConfigurationDefinition Definition, string? RawJson, long? Version,
    string? Revision, ManagedJsonConfigurationSourceRegistration? Source, JsonObject? FileRoot = null)
{
    internal string SourceKey => Source?.SourceKey ?? ConfigurationTargetReader.STORE_SOURCE_KEY;
    internal ConfigurationMutationTargetKind Kind => Source is null
        ? ConfigurationMutationTargetKind.MonicaEffectiveStore : ConfigurationMutationTargetKind.ManagedJsonFile;
}
