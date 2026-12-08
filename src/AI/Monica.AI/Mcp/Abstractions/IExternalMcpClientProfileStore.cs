using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Abstractions;

/// <summary>
/// Persists runtime-managed external MCP client profiles.
/// </summary>
public interface IExternalMcpClientProfileStore
{
    /// <summary>
    /// Loads all user-managed external MCP client profiles. Missing storage returns an empty list;
    /// corrupt structure or identity and unreadable storage fail. Invalid connection settings remain editable.
    /// </summary>
    Task<IReadOnlyList<ExternalMcpClientProfile>> LoadAsync(CancellationToken ct = default);

    /// <summary>
    /// Validates and persists a user-managed profile. Existing profiles are matched by trimmed,
    /// case-insensitive name. Invalid existing store structure prevents the write.
    /// </summary>
    Task SaveAsync(ExternalMcpClientProfile profile, CancellationToken ct = default);

    /// <summary>
    /// Removes a user-managed profile by trimmed, case-insensitive name. Invalid existing store structure
    /// prevents the write. Returns false if the profile does not exist.
    /// </summary>
    Task<bool> DeleteAsync(string name, CancellationToken ct = default);
}
