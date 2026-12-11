using Microsoft.Extensions.Configuration;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

internal static class ManagedJsonConfigurationSourceRegistry
{
    private const string PROPERTY_KEY = "Monica.Configuration.ManagedJsonSources";

    internal static void Set(IConfigurationBuilder builder, IReadOnlyList<ManagedJsonConfigurationSourceRegistration> sources, bool jsonOnly) =>
        builder.Properties[PROPERTY_KEY] = new Registration(sources, jsonOnly);

    internal static IReadOnlyList<ManagedJsonConfigurationSourceRegistration> Get(IConfiguration configuration) => Read(configuration).Sources;

    internal static ManagedJsonConfigurationSourceRegistration? Resolve(IConfiguration configuration, ConfigurationDefinition definition)
    {
        var registry = Read(configuration);
        var matches = registry.Sources.Where(source => source.Owns(definition)).ToArray();
        if (matches.Length > 1)
            throw new InvalidOperationException($"Multiple JSON files own definition '{definition.DefinitionKey}'.");
        if (matches.Length == 1) return matches[0];
        if (!registry.JsonOnly) return null;
        if (registry.Sources.Count == 1) return registry.Sources[0];
        throw new InvalidOperationException($"Definition '{definition.DefinitionKey}' has no managed JSON write target.");
    }

    private static Registration Read(IConfiguration configuration) =>
        configuration is IConfigurationBuilder builder && builder.Properties.TryGetValue(PROPERTY_KEY, out var value)
            && value is Registration registration ? registration : new([], false);

    private sealed record Registration(IReadOnlyList<ManagedJsonConfigurationSourceRegistration> Sources, bool JsonOnly);
}
