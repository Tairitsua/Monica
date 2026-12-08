namespace Monica.Configuration.Models;

/// <summary>
/// Describes the active Monica.Configuration storage bundle.
/// </summary>
public sealed record ConfigurationStorageOverview
{
    /// <summary>
    /// Gets the effective value store.
    /// </summary>
    public required ConfigurationStoreDescriptor EffectiveValueStore { get; init; }

    /// <summary>
    /// Gets the history store.
    /// </summary>
    public required ConfigurationStoreDescriptor HistoryStore { get; init; }

    /// <summary>
    /// Gets the metadata store.
    /// </summary>
    public required ConfigurationStoreDescriptor MetadataStore { get; init; }

    /// <summary>
    /// Gets whether a change notifier is registered.
    /// </summary>
    public bool HasChangeNotifier { get; init; }

    /// <summary>Gets the registered change notifiers and their declared destinations in registration order.</summary>
    public IReadOnlyList<ConfigurationNotifierDescriptor> Notifiers { get; init; } = [];
}

/// <summary>Identifies a notifier registration without sending a signal.</summary>
/// <param name="Provider">Concrete provider name.</param>
/// <param name="Channel">Configured destination, or null when the provider does not expose one.</param>
public sealed record ConfigurationNotifierDescriptor(string Provider, string? Channel);
