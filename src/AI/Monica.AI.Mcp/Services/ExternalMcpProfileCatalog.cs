using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Monica.AI.Skills.Internal;
using Monica.Core.Configuration;
using Monica.AI.Mcp.Models;

namespace Monica.AI.Mcp.Services;

internal sealed class ExternalMcpProfileCatalog(
    LocalMcpServerCatalog localCatalog,
    IEnumerable<ExternalMcpClientProfile> codeProfiles,
    IOptionsMonitor<OptionsMcpClients> options,
    IDataProtectionProvider protection)
{
    private readonly IReadOnlyList<ExternalMcpClientProfile> _codeProfiles = codeProfiles
        .Select(static profile => profile.Normalize(ExternalMcpClientProfileOrigin.Code))
        .ToList();

    internal bool HasProtectedEntryName(string name) => localCatalog.HasProtectedEntryName(name)
        || _codeProfiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase));

    internal OptionsMcpClients Current => options.CurrentValue;

    internal IReadOnlyList<ExternalMcpClientProfile> GetProfiles(OptionsMcpClients settings)
    {
        var profiles = new List<ExternalMcpClientProfile>(_codeProfiles);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _codeProfiles)
        {
            if (localCatalog.HasProtectedEntryName(profile.Name) || !names.Add(profile.Name))
                throw new InvalidOperationException($"MCP client name '{profile.Name}' conflicts with a code-defined or local entry.");
        }

        foreach (var row in settings.Profiles)
        {
            var profile = Resolve(row);
            var name = profile.Name.Trim();
            if (localCatalog.HasProtectedEntryName(name) || !names.Add(name))
                throw new InvalidDataException($"External MCP profile name '{name}' conflicts with another MCP entry.");

            // Use the logical identity for runtime gates; preserve the persisted connection values.
            profiles.Add(profile with { Name = name });
        }

        return profiles.OrderBy(static profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal ExternalMcpClientProfile Resolve(McpClientSettings row)
    {
        var profile = row.ToProfile();
        if (row.RequestHeaders is null) return profile;
        try
        {
            var payload = Protector(row.Name, row.Endpoint).Unprotect(row.RequestHeaders.ProtectedValue);
            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(payload) ?? throw new JsonException();
            return profile with { Headers = new(headers, StringComparer.OrdinalIgnoreCase) };
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // A missing key ring must not turn an authenticated client into an anonymous connection.
            return profile with { CannotReadHeaders = true };
        }
    }

    internal McpClientSettings Stage(IOptionsEdit<OptionsMcpClients> edit, ExternalMcpClientProfile profile)
    {
        var current = edit.Value.Profiles.SingleOrDefault(item =>
            string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        var name = current?.Name ?? profile.Name;
        var retain = !profile.ClearStoredHeaders && profile.Headers.Count == 0 && current?.RequestHeaders is not null;
        if (retain && !string.Equals(current!.Endpoint, profile.Endpoint, StringComparison.Ordinal))
            throw new AISettingsEditException(OptionsWriteStatus.ValidationFailed);

        var settings = new McpClientSettings
        {
            Name = name, Endpoint = profile.Endpoint, TransportMode = profile.TransportMode,
            Description = profile.Description, ConnectionTimeoutSeconds = profile.ConnectionTimeoutSeconds,
            IsAgentToolEnabled = profile.IsAgentToolEnabled,
            RequestHeaders = retain ? current!.RequestHeaders : profile.Headers.Count == 0 ? null : new()
            {
                ProtectedValue = Protector(name, profile.Endpoint).Protect(JsonSerializer.Serialize(profile.Headers))
            }
        };
        if (!retain)
        {
            edit.UpsertItem(x => x.Profiles, settings);
            return settings;
        }

        // Patch metadata only. The caller may see the header container with a redacted ciphertext.
        edit.UpdateItem(x => x.Profiles, name, item =>
        {
            if (settings.Description != item.Value.Description) item.Set(x => x.Description, settings.Description);
            if (settings.TransportMode != item.Value.TransportMode) item.Set(x => x.TransportMode, settings.TransportMode);
            if (settings.ConnectionTimeoutSeconds != item.Value.ConnectionTimeoutSeconds)
                item.Set(x => x.ConnectionTimeoutSeconds, settings.ConnectionTimeoutSeconds);
            if (settings.IsAgentToolEnabled != item.Value.IsAgentToolEnabled)
                item.Set(x => x.IsAgentToolEnabled, settings.IsAgentToolEnabled);
        });
        return settings;
    }

    // This purpose identifies persisted headers independently of the assembly name.
    private IDataProtector Protector(string name, string endpoint) =>
        protection.CreateProtector("Monica.Mcp.RequestHeaders.v1", name.ToUpperInvariant(), endpoint);
}
