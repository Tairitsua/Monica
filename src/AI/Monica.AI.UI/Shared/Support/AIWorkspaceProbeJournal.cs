using System.Collections.Concurrent;
using Monica.AI.UI.UIAgentCapabilities.State;
using Monica.AI.UI.UIProvider.State;

namespace Monica.AI.UI.Shared.Support;

/// <summary>Keeps observed probe results in this browser circuit, keyed by record and configuration revision.</summary>
internal sealed class AIWorkspaceProbeJournal
{
    internal ConcurrentDictionary<(long Revision, string Provider, string Model), ProviderProbeOutcome> Providers { get; } = new();
    internal ConcurrentDictionary<(long Revision, string Entry), CapabilityProbeOutcome> Mcp { get; } = new();
}
