namespace Monica.Configuration.Models;

/// <summary>A privileged editing baseline. Values, provider contributions and file revisions belong to one read.</summary>
public sealed record ConfigurationEditableScopeSnapshot
{
    /// <summary>The reviewed definition including its schema hash.</summary>
    public required ConfigurationDefinition Definition { get; init; }

    /// <summary>The selected scope followed by its concrete descendants, including empty containers.</summary>
    public required IReadOnlyList<ConfigurationEditableScopeValue> Values { get; init; }

    /// <summary>The effective document observed alongside the loaded providers. Null indicates first use.</summary>
    public ConfigurationEffectiveValueDocument? PersistedDocument { get; init; }

    /// <summary>Persisted definition sections and whole-file revisions keyed by source identity.</summary>
    public required IReadOnlyDictionary<string, ConfigurationJsonFilePhysicalValuesSnapshot> FileSources { get; init; }

    /// <summary>The reviewed scope including its own source chain.</summary>
    public ConfigurationEditableScopeValue Scope => Values[0];

    /// <summary>Finds distinct effective owners of a write, including the owning container for a new item.</summary>
    /// <remarks>Multiple owners or a read-only owner prevent a whole-container write. An empty result uses the managed store.</remarks>
    public IReadOnlyList<ConfigurationSourceDescriptor> GetWriteSources(LogicalPath path)
    {
        if (!IsWithin(path, Scope.Value.LogicalPath))
            throw new ArgumentException("The write path is outside the reviewed scope.", nameof(path));
        var entries = Values.Where(entry => IsWithin(entry.Value.LogicalPath, path)).ToArray();
        if (entries.Length == 0)
        {
            var parent = Values.LastOrDefault(entry => IsWithin(path, entry.Value.LogicalPath));
            if (parent is not null)
                entries = Values.Where(entry => IsWithin(entry.Value.LogicalPath, parent.Value.LogicalPath)).ToArray();
        }
        return entries.Select(entry => entry.SourceChain.Values.FirstOrDefault(value => value.IsEffective)?.Source
                ?? entry.SourceChain.AncestorBarrierSource).OfType<ConfigurationSourceDescriptor>().DistinctBy(source => source.SourceKey, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsWithin(LogicalPath path, LogicalPath scope) =>
        path.Segments.Take(scope.Depth).SequenceEqual(scope.Segments);
}

/// <summary>An effective value and its provider-specific contributions at the same concrete path.</summary>
public sealed record ConfigurationEditableScopeValue(ConfigurationEffectiveValue Value, ConfigurationSourceChain SourceChain)
{
    /// <summary>The provider-topology revision captured with this value for source-targeted review.</summary>
    public string? SourceChainRevision { get; init; }
}
