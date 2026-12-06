using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Abstractions;

/// <summary>
/// Persists runtime-managed external MCP client profiles.
/// </summary>
/// <remarks>
/// The default file-backed implementation returns an empty list while its store file is missing or blank.
/// When the store file exists but cannot be parsed, every operation throws an <see cref="InvalidDataException"/>
/// that names the file and wraps the parser failure, and the file is left unchanged: an unreadable store is never
/// mistaken for an empty one and never overwritten.
/// </remarks>
public interface IExternalMcpClientProfileStore
{
    /// <summary>
    /// Loads all user-managed external MCP client profiles.
    /// </summary>
    /// <returns>The stored profiles, or an empty list when the store has no content.</returns>
    /// <exception cref="InvalidDataException">The store file exists but cannot be parsed.</exception>
    Task<IReadOnlyList<ExternalMcpClientProfile>> LoadAsync(CancellationToken ct = default);

    /// <summary>
    /// Persists a user-managed profile. Existing profiles are matched by name.
    /// </summary>
    /// <exception cref="InvalidDataException">The store file exists but cannot be parsed. Nothing is written.</exception>
    Task SaveAsync(ExternalMcpClientProfile profile, CancellationToken ct = default);

    /// <summary>
    /// Removes a user-managed profile by name.
    /// </summary>
    /// <exception cref="InvalidDataException">The store file exists but cannot be parsed. Nothing is written.</exception>
    Task<bool> DeleteAsync(string name, CancellationToken ct = default);
}
