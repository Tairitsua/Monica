using Monica.AI.Mcp.Models;
using System.Collections.Concurrent;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.AI.UI.Provider.State;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Keeps observed probe results in this browser circuit, keyed by record and configuration revision.</summary>
internal sealed class AIWorkspaceProbeJournal
{
    internal ConcurrentDictionary<(long Revision, string Provider, string Model), ProviderProbeOutcome> Providers { get; } = new();
    internal ConcurrentDictionary<(long Revision, string Entry), CapabilityProbeOutcome> Mcp { get; } = new();

    internal bool HasIssue(long revision, McpCapabilityEntry entry) =>
        Mcp.TryGetValue((revision, entry.Key), out var probe)
            ? probe.Error is not null || probe.Result is { Success: false }
            : !string.IsNullOrWhiteSpace(entry.DiscoveryError);
}
