namespace Monica.Configuration.Models;

/// <summary>Describes the configured metadata, value and audit store and its change notifiers.</summary>
public sealed record ConfigurationStorageOverview
{
    public required ConfigurationStoreDescriptor Store { get; init; }
    /// <summary>Whether the registered store implements snapshot persistence, independent of host opt-in.</summary>
    public bool SupportsSnapshots { get; init; }
    public bool HasChangeNotifier { get; init; }
    public IReadOnlyList<ConfigurationNotifierDescriptor> Notifiers { get; init; } = [];
}

/// <summary>Identifies a notifier registration without sending a signal.</summary>
public sealed record ConfigurationNotifierDescriptor(string Provider, string? Channel);
