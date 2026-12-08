namespace Monica.StateStore.Models;

/// <summary>Describes the outcome of reading one physical key through its provider.</summary>
public enum StateStoreDiagnosticKeyOutcome
{
    /// <summary>The key has the representation this provider reads.</summary>
    Found,
    /// <summary>The physical key is absent, including an entry whose expiry has elapsed.</summary>
    Missing,
    /// <summary>A physical key exists but lacks the representation this provider reads.</summary>
    Incompatible
}

/// <summary>Point-in-time diagnostic evidence for a stored key. Values and TTL are available only for a found key.</summary>
/// <param name="Outcome">Whether the key has the provider's representation.</param>
/// <param name="RawValue">The exact stored value when found.</param>
/// <param name="ETag">The stored comparison token, if present.</param>
/// <param name="Ttl">The expiry snapshot when found.</param>
public sealed record StateStoreDiagnosticKey(
    StateStoreDiagnosticKeyOutcome Outcome, string? RawValue = null, string? ETag = null, StateStoreKeyTtlSnapshot? Ttl = null);
