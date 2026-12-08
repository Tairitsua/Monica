using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;

namespace Monica.Core.Modularity.Diagnostics.Models;

/// <summary>A portable resource activation observation containing safe names rather than runtime Type objects.</summary>
public sealed record ResourceActivationObservation
{
    /// <summary>Gets the module-prefixed identity within the serving host.</summary>
    public required string Key { get; init; }
    /// <summary>Gets the implementation's CLR name, or null for an opaque factory.</summary>
    public string? ImplementationTypeName { get; init; }
    /// <summary>Gets the declaring owner or resource anchor's CLR name, or null for unowned infrastructure.</summary>
    public string? RegistrationOwnerTypeName { get; init; }
    /// <summary>Gets the portable identity of the module publishing the observation, when known.</summary>
    public string? ModuleId { get; init; }
    /// <summary>Gets the native capability responsible for admission.</summary>
    public required TypeActivationKind Kind { get; init; }
    /// <summary>Gets the current activation decision.</summary>
    public required ActivationMode Mode { get; init; }
    /// <summary>Gets the module-authored explanation without configuration or exception payloads.</summary>
    public required string Reason { get; init; }
    /// <summary>Gets the optional framework reason code used for localized presentation.</summary>
    public ResourceActivationReasonCode? ReasonCode { get; init; }
}
