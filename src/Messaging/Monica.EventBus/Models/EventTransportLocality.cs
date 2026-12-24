namespace Monica.EventBus.Models;

/// <summary>Indicates whether a provider can deliver outside this host.</summary>
public enum EventTransportLocality
{
    /// <summary>Dispatches only to this process. Not eligible for shared Outbox delivery.</summary>
    InProcess,
    /// <summary>Can reach consumers on other hosts.</summary>
    CrossHost
}

/// <summary>Immutable registration metadata. A null key selects the default event bus.</summary>
public sealed record EventTransportRegistration(string? ServiceKey, EventTransportLocality Locality);
