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

    internal async Task<IReadOnlyDictionary<string, ConfigurationTargetDocument>> ReadAsync(
        IReadOnlyList<ConfigurationDefinition> definitions, CancellationToken ct)
    {
        var results = new Dictionary<string, ConfigurationTargetDocument>(StringComparer.OrdinalIgnoreCase);
        if (definitions.Count == 0) return results;
        var documents = await services.GetRequiredService<IConfigurationStore>().GetManyAsync(
            definitions.Select(definition => definition.DefinitionKey).ToArray(), ct);
        foreach (var (definition, document) in definitions.Zip(documents))
            results.Add(definition.DefinitionKey, new(definition, document?.Json, document?.Version));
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
            if (contribution.Origin.ProviderType != typeof(MonicaConfigurationProvider))
            {
                builder.Add(new ConfigurationValueProjectionSource(new(contribution.Values, contribution.Shapes)));
                continue;
            }
            replaced = true;
            var values = contribution.Values.Where(pair => !IsSection(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var shapes = contribution.Shapes.Where(pair => !IsSection(pair.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var projection = ProjectTarget(target.Definition, rawJson);
            foreach (var (key, value) in projection.Values) values[key] = value;
            foreach (var (key, shape) in projection.Shapes) shapes[key] = shape;
            builder.Add(new ConfigurationValueProjectionSource(new(values, shapes)));
        }
        if (!replaced)
            builder.Add(new ConfigurationValueProjectionSource(ProjectTarget(target.Definition, rawJson)));
        return builder.Build();
    }

    internal static ConfigurationValueProjection ProjectTarget(ConfigurationDefinition definition, string? rawJson)
    {
        if (rawJson is not null)
        {
            using var document = JsonDocument.Parse(ConfigurationObjectMaterializer.ProjectJson(definition, rawJson));
            // A store document is an overlay. An empty root supplies no values, so omitted properties inherit inputs/defaults.
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Any())
                return ConfigurationValueProjectionFactory.Create(definition.SectionPath, document.RootElement);
        }
        return new(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, ConfigurationValueShape>(StringComparer.OrdinalIgnoreCase));
    }
}

internal sealed record ConfigurationTargetDocument(ConfigurationDefinition Definition, string? RawJson, long? Version);
