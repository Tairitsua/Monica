using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Support;

/// <summary>
/// Describes the write ownership resolved for an exact logical write path.
/// </summary>
internal enum ConfigurationWriteOwnershipKind
{
    /// <summary>
    /// No effective provider claims the path; writes target Monica's effective store.
    /// </summary>
    Empty,

    /// <summary>
    /// One writable provider owns the entire write path.
    /// </summary>
    SingleWritable,

    /// <summary>
    /// One read-only provider owns or blocks the write path.
    /// </summary>
    ReadOnly,

    /// <summary>
    /// Multiple distinct providers contribute to the write path, preventing a single-target container write.
    /// </summary>
    Mixed
}

/// <summary>
/// Resolved write-target ownership for one configuration logical path.
/// </summary>
internal sealed record ConfigurationWriteOwnership(
    ConfigurationWriteOwnershipKind Kind,
    ConfigurationSourceDescriptor? Source,
    IReadOnlyList<ConfigurationSourceDescriptor> Sources)
{
    /// <summary>
    /// Gets whether the write path can be safely staged to a single writable target.
    /// </summary>
    public bool CanWrite => Kind is ConfigurationWriteOwnershipKind.Empty or ConfigurationWriteOwnershipKind.SingleWritable;

    /// <summary>
    /// Gets the external target source when <see cref="CanWrite"/> is true and the owner is an external source;
    /// otherwise null for Monica's effective store.
    /// </summary>
    public ConfigurationSourceDescriptor? WritableTargetSource =>
        Kind == ConfigurationWriteOwnershipKind.SingleWritable ? Source : null;

    /// <summary>
    /// Gets a display-ready comma-separated list of participating source names.
    /// </summary>
    public string DescribeSources()
    {
        return string.Join(", ", Sources.Select(static source => source.DisplayName));
    }
}

/// <summary>
/// Resolves exact write-path ownership and paired concurrency tokens from an editable scope snapshot.
/// </summary>
internal static class ConfigurationContainerSourceOwnership
{
    /// <summary>
    /// Resolves ownership for <paramref name="path"/> from a paired editable snapshot.
    /// </summary>
    internal static ConfigurationWriteOwnership Resolve(ConfigurationEditableScopeSnapshot snapshot, LogicalPath path)
    {
        var sources = snapshot.GetWriteSources(path);
        return Classify(sources);
    }

    /// <summary>
    /// Resolves ownership for <paramref name="path"/> from a scalar effective-value map without guessing from unrelated siblings.
    /// </summary>
    internal static ConfigurationWriteOwnership ResolveFromScalarMap(
        LogicalPath path,
        IReadOnlyDictionary<LogicalPath, ConfigurationEffectiveValue> scalarEffectiveValues,
        ConfigurationEffectiveValue? exactFallback = null)
    {
        var exact = scalarEffectiveValues.GetValueOrDefault(path)?.EffectiveSource
                    ?? (exactFallback is not null && exactFallback.LogicalPath.Equals(path) ? exactFallback.EffectiveSource : null);
        if (exact is not null)
        {
            return Classify([exact]);
        }

        var descendants = scalarEffectiveValues
            .Where(pair => IsPrefix(path, pair.Key))
            .Select(pair => pair.Value.EffectiveSource)
            .OfType<ConfigurationSourceDescriptor>()
            .DistinctBy(static source => source.SourceKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (descendants.Length > 0)
        {
            return Classify(descendants);
        }

        var ancestor = scalarEffectiveValues
            .Where(pair => IsPrefix(pair.Key, path))
            .OrderByDescending(pair => pair.Key.Depth)
            .Select(pair => pair.Value.EffectiveSource)
            .FirstOrDefault(static source => source is not null);
        return ancestor is not null
            ? Classify([ancestor])
            : new ConfigurationWriteOwnership(ConfigurationWriteOwnershipKind.Empty, null, []);
    }

    /// <summary>
    /// Resolves the paired whole-file revision from <paramref name="snapshot"/> for an external source target.
    /// </summary>
    internal static string? ResolveExpectedSourceRevision(
        ConfigurationEditableScopeSnapshot? snapshot,
        ConfigurationSourceDescriptor? source)
    {
        if (snapshot is null || source is not { Kind: not ConfigurationSourceKind.MonicaEffectiveStore })
        {
            return null;
        }

        return snapshot.FileSources.TryGetValue(source.SourceKey, out var fileSnapshot)
            ? fileSnapshot.Revision
            : null;
    }

    /// <summary>
    /// Resolves the paired Monica effective-store document version from <paramref name="snapshot"/>.
    /// </summary>
    /// <remarks>
    /// Version zero represents a confirmed absent document so first-use writes participate in optimistic concurrency.
    /// </remarks>
    internal static long? ResolveEffectiveStoreVersion(ConfigurationEditableScopeSnapshot snapshot)
    {
        if (snapshot.PersistedDocument is not null)
        {
            return snapshot.PersistedDocument.Version;
        }

        return snapshot.Scope.Value.IsUnpersisted ? null : 0L;
    }

    /// <summary>
    /// Resolves the Monica effective-store version from a single effective value when no full snapshot is present.
    /// </summary>
    internal static long? ResolveEffectiveStoreVersion(ConfigurationEffectiveValue effectiveValue)
    {
        if (effectiveValue.Version is not null)
        {
            return effectiveValue.Version;
        }

        return effectiveValue.IsUnpersisted ? null : 0L;
    }

    private static ConfigurationWriteOwnership Classify(IReadOnlyList<ConfigurationSourceDescriptor> sources)
    {
        if (sources.Count == 0)
        {
            return new ConfigurationWriteOwnership(ConfigurationWriteOwnershipKind.Empty, null, []);
        }

        if (sources.Count > 1)
        {
            return new ConfigurationWriteOwnership(ConfigurationWriteOwnershipKind.Mixed, null, sources);
        }

        var single = sources[0];
        if (!single.IsWritable)
        {
            return new ConfigurationWriteOwnership(ConfigurationWriteOwnershipKind.ReadOnly, single, sources);
        }

        return new ConfigurationWriteOwnership(ConfigurationWriteOwnershipKind.SingleWritable, single, sources);
    }

    private static bool IsPrefix(LogicalPath ancestor, LogicalPath path)
    {
        if (ancestor.Depth > path.Depth)
        {
            return false;
        }

        for (var index = 0; index < ancestor.Depth; index++)
        {
            if (!ancestor.Segments[index].Equals(path.Segments[index]))
            {
                return false;
            }
        }

        return true;
    }
}
