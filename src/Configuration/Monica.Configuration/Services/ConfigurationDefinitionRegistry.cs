using Monica.Configuration.Abstractions;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services;

/// <summary>
/// In-process registry of configuration definitions known to this service.
/// </summary>
internal sealed class ConfigurationDefinitionRegistry : IConfigurationDefinitionRegistry
{
    private Dictionary<string, ConfigurationDefinition>? _definitions;

    // Composition publishes one validated batch. Readers can see an empty registry before discovery finishes.
    internal void Publish(IEnumerable<ConfigurationDefinition> definitions)
    {
        var snapshot = definitions.ToDictionary(d => d.DefinitionKey, StringComparer.OrdinalIgnoreCase);
        ValidateSections(snapshot.Values);
        if (Interlocked.CompareExchange(ref _definitions, snapshot, null) is not null)
            throw new InvalidOperationException("Configuration definitions have already been published.");
    }

    private static void ValidateSections(IReadOnlyCollection<ConfigurationDefinition> definitions)
    {
        var owners = new Dictionary<string, ConfigurationDefinition>(definitions.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
        {
            if (!owners.TryAdd(definition.SectionPath, definition))
                throw new InvalidOperationException(
                    $"Configuration section path '{definition.SectionPath}' is used by both '{owners[definition.SectionPath].DefinitionKey}' and '{definition.DefinitionKey}'. " +
                    "Choose distinct section paths.");
        }

        // Check complete segments only. Siblings may share any number of grouping sections.
        foreach (var definition in definitions)
        {
            if (definition.Kind != ConfigurationKind.Managed) continue;
            var path = definition.SectionPath;
            for (var i = path.IndexOf(':'); i >= 0; i = path.IndexOf(':', i + 1))
            {
                if (owners.TryGetValue(path[..i], out var parent) && parent.Kind == ConfigurationKind.Managed)
                    throw new InvalidOperationException(
                        $"Managed configuration '{parent.DefinitionKey}' owns '{parent.SectionPath}', which contains '{path}' owned by '{definition.DefinitionKey}'. " +
                        "Use sibling sections or one definition for the entire subtree.");
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ConfigurationDefinition> GetAll()
    {
        return Volatile.Read(ref _definitions) is { } definitions
            ? [.. definitions.Values.OrderBy(x => x.DefinitionKey, StringComparer.OrdinalIgnoreCase)]
            : [];
    }

    /// <inheritdoc />
    public ConfigurationDefinition GetRequired(string definitionKey)
    {
        return TryGet(definitionKey, out var definition)
            ? definition!
            : throw new ConfigurationDefinitionNotFoundException(definitionKey);
    }

    /// <inheritdoc />
    public bool TryGet(string definitionKey, out ConfigurationDefinition? definition)
    {
        definition = Volatile.Read(ref _definitions)?.GetValueOrDefault(definitionKey);
        return definition is not null;
    }
}
