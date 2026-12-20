using Microsoft.Extensions.Options;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;

namespace Monica.AI.AgentCapabilities.Services;

/// <summary>Isolates chat contributors from the live policy and tracks host-local changes.</summary>
internal sealed class AgentCapabilityStateSource(IOptionsMonitor<AgentCapabilityState> settings)
    : IAgentCapabilityStateSource
{
    private readonly Lock _gate = new();
    private AgentCapabilityState? _active;
    private long _revision;

    public Task<AgentCapabilityState> LoadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var state = settings.CurrentValue;
            if (!ReferenceEquals(_active, state))
            {
                if (_active is null || !SamePolicy(_active, state)) _revision++;
                _active = state;
            }

            return Task.FromResult(new AgentCapabilityState
            {
                Revision = _revision,
                SkillsEnabled = state.SkillsEnabled,
                McpEnabled = state.McpEnabled,
                SkillEntries = new(state.SkillEntries, StringComparer.OrdinalIgnoreCase),
                McpEntries = new(state.McpEntries, StringComparer.OrdinalIgnoreCase),
                SkillMcpServers = new(state.SkillMcpServers, StringComparer.OrdinalIgnoreCase)
            });
        }
    }

    private static bool SamePolicy(AgentCapabilityState first, AgentCapabilityState second) =>
        first.SkillsEnabled == second.SkillsEnabled && first.McpEnabled == second.McpEnabled &&
        SameEntries(first.SkillEntries, second.SkillEntries) && SameEntries(first.McpEntries, second.McpEntries) &&
        SameEntries(first.SkillMcpServers, second.SkillMcpServers);

    private static bool SameEntries(Dictionary<string, bool> first, Dictionary<string, bool> second) =>
        first.Count == second.Count && first.All(pair => second.TryGetValue(pair.Key, out var value) && pair.Value == value);
}
