using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Services;

internal sealed class ExternalMcpProfileCatalog(
    LocalMcpServerCatalog localCatalog,
    IEnumerable<ExternalMcpClientProfile> codeProfiles,
    IExternalMcpClientProfileStore profileStore)
{
    private readonly IReadOnlyList<ExternalMcpClientProfile> _codeProfiles = codeProfiles
        .Select(static profile => profile.Normalize(ExternalMcpClientProfileOrigin.Code))
        .ToList();

    internal bool HasProtectedEntryName(string name) => localCatalog.HasProtectedEntryName(name)
        || _codeProfiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase));

    internal async Task<IReadOnlyList<ExternalMcpClientProfile>> GetProfilesAsync(
        CancellationToken cancellationToken = default)
    {
        var profiles = new List<ExternalMcpClientProfile>(_codeProfiles);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _codeProfiles)
        {
            if (localCatalog.HasProtectedEntryName(profile.Name) || !names.Add(profile.Name))
                throw new InvalidOperationException($"MCP client name '{profile.Name}' conflicts with a code-defined or local entry.");
        }

        foreach (var profile in await profileStore.LoadAsync(cancellationToken))
        {
            var name = profile.Name.Trim();
            if (localCatalog.HasProtectedEntryName(name) || !names.Add(name))
                throw new InvalidDataException($"External MCP profile name '{name}' conflicts with another MCP entry.");

            // Use the logical identity for runtime gates; preserve the persisted connection values.
            profiles.Add(profile with { Name = name });
        }

        return profiles.OrderBy(static profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
