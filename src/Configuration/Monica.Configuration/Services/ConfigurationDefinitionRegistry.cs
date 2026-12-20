using Monica.Configuration.Abstractions;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services;

/// <summary>
/// In-process registry of configuration definitions known to this service.
/// </summary>
internal sealed class ConfigurationDefinitionRegistry : IConfigurationDefinitionRegistry
{
    private readonly object _gate = new();
    private Dictionary<string, ConfigurationDefinition> _definitions = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public void Register(ConfigurationDefinition definition)
    {
        RegisterRange([definition]);
    }

    /// <summary>
    /// Atomically publishes a complete definition batch so readers never observe a partially scanned host catalog.
    /// </summary>
    public void RegisterRange(IEnumerable<ConfigurationDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var additions = definitions.ToArray();
        if (additions.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            var updated = new Dictionary<string, ConfigurationDefinition>(
                Volatile.Read(ref _definitions),
                StringComparer.OrdinalIgnoreCase);
            var sectionsChanged = false;
            foreach (var definition in additions)
            {
                ArgumentNullException.ThrowIfNull(definition);
                sectionsChanged |= !updated.TryGetValue(definition.DefinitionKey, out var previous)
                    || previous.Kind != definition.Kind
                    || !string.Equals(previous.SectionPath, definition.SectionPath, StringComparison.OrdinalIgnoreCase);
                updated[definition.DefinitionKey] = definition;
            }

            if (sectionsChanged) ValidateSections(updated.Values);
            Volatile.Write(ref _definitions, updated);
        }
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
        return [.. Volatile.Read(ref _definitions).Values.OrderBy(x => x.DefinitionKey, StringComparer.OrdinalIgnoreCase)];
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
        return Volatile.Read(ref _definitions).TryGetValue(definitionKey, out definition);
    }
}
