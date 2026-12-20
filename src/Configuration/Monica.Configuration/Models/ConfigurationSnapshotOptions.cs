namespace Monica.Configuration.Models;

/// <summary>Host policy for saved snapshots. Configure through UseSnapshots. The default scope is all Managed definitions.</summary>
public sealed class ConfigurationSnapshotOptions
{
    /// <summary>Restricts capture to matching Managed definitions. Existing snapshots retain their original membership.</summary>
    public Func<ConfigurationDefinition, bool> Include { get; set; } = static _ => true;

    /// <summary>Capture the selected set whenever one of its documents changes. Defaults to manual capture only.</summary>
    public bool CaptureOnChange { get; set; }

    /// <summary>Prevent deletion of the newest snapshot. Defaults to false.</summary>
    public bool ProtectLatest { get; set; }

    /// <summary>Sets the capture scope to the supplied case-insensitive category names.</summary>
    public void IncludeCategories(params string[] categories)
    {
        var names = categories.Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) throw new ArgumentException("Specify at least one category.", nameof(categories));
        Include = definition => definition.Category is { } category && names.Contains(category);
    }
}
