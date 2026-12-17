namespace Monica.Core.DependencyInjection.Models;

/// <summary>
/// Represents a point-in-time snapshot of the finalized service collection.
/// </summary>
public sealed class DependencyInjectionDiagnosticsSnapshot
{
    /// <summary>
    /// Gets when the snapshot was materialized.
    /// </summary>
    public required DateTimeOffset CapturedAt { get; init; }

    /// <summary>
    /// Gets every descriptor from the finalized service collection.
    /// </summary>
    public IReadOnlyList<DependencyInjectionDescriptorInfo> Descriptors { get; init; } = [];

    /// <summary>
    /// Gets the total descriptor count.
    /// </summary>
    public int TotalDescriptorCount { get; init; }

    /// <summary>
    /// Gets the number of keyed descriptors.
    /// </summary>
    public int KeyedDescriptorCount { get; init; }

    /// <summary>
    /// Gets the number of descriptors backed by factory delegates.
    /// </summary>
    public int FactoryDescriptorCount { get; init; }

    /// <summary>
    /// Gets the number of descriptors backed by implementation instances.
    /// </summary>
    public int InstanceDescriptorCount { get; init; }
}
