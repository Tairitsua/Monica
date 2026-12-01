namespace Monica.StateStore.Models;

/// <summary>Configured backend evidence supplied by a provider. A destination identifies a configured route to storage.</summary>
/// <param name="ConnectionKind">Provider-defined connection kind, when applicable.</param>
/// <param name="Endpoint">Credential-free configured endpoint or component name.</param>
/// <param name="DatabaseIndex">Effective database index, when the backend uses indexed databases.</param>
/// <param name="KeyPrefix">Literal provider prefix. Null or empty denotes the entire Redis database.</param>
public sealed record StateStoreTarget(string? ConnectionKind, string Endpoint, int? DatabaseIndex = null, string? KeyPrefix = null);
