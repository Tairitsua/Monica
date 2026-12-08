using Monica.StateStore.Models;

namespace Monica.StateStore.Abstractions;

/// <summary>Provides a point-in-time read of a diagnostic key and distinguishes absence from an incompatible record.</summary>
public interface IStateStoreDiagnosticKeyReader
{
    /// <summary>Reads the provider's stored value, ETag and expiry together. Cancellation and transport failures propagate.</summary>
    Task<StateStoreDiagnosticKey> ReadDiagnosticKeyAsync(string key, CancellationToken cancellationToken = default);
}
