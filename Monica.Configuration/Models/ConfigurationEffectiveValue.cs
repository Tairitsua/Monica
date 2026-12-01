namespace Monica.Configuration.Models;

/// <summary>
/// Describes the current effective value at one logical path.
/// </summary>
public sealed record ConfigurationEffectiveValue
{
    /// <summary>Whether the effective contribution is a validated temporary seed, with no stored version.</summary>
    public bool IsUnpersisted { get; init; }

    /// <summary>Gets the process-local Startup admission outcome, or null for Managed settings.</summary>
    public ConfigurationStartupStatus? StartupStatus { get; init; }

    /// <summary>Gets deployment candidate diagnostics for Startup values; the ordinary value remains frozen actual state.</summary>
    public ConfigurationStartupCandidate? StartupCandidate { get; init; }

    /// <summary>
    /// Gets the definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets the logical path.
    /// </summary>
    public required LogicalPath LogicalPath { get; init; }

    /// <summary>
    /// Gets the projected Microsoft configuration path.
    /// </summary>
    public string? ConfigurationPath { get; init; }

    /// <summary>
    /// Gets the effective display value. Sensitive values are omitted unless the read explicitly requests disclosure.
    /// </summary>
    public string? DisplayValue { get; init; }

    /// <summary>Typed effective snapshot for JSON comparison. Missing and undisclosed values return null.
    /// A present JSON null retains its stored representation.</summary>
    public ConfigurationStoredValue? SnapshotValue { get; init; }

    /// <summary>
    /// Gets whether the value is sensitive.
    /// </summary>
    public bool IsSensitive { get; init; }

    /// <summary>
    /// Gets the effective document version.
    /// </summary>
    public long? Version { get; init; }

    /// <summary>
    /// Gets the runtime provider that currently supplies this scalar value.
    /// </summary>
    /// <remarks>
    /// This is null for object, dictionary, list, and root snapshots because those values can be composed from
    /// multiple providers.
    /// </remarks>
    public ConfigurationSourceDescriptor? EffectiveSource { get; init; }
}
