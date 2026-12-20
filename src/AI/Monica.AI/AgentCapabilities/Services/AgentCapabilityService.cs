using Monica.AI.Mcp.Models;
using Monica.AI.Configuration.Services;
using Monica.Core.Configuration;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;

namespace Monica.AI.AgentCapabilities.Services;

internal sealed class AgentCapabilityService(
    IAgentCapabilityStateSource stateStore,
    IEnumerable<IAgentCapabilitySource> sources,
    IOptionsEditor<AgentCapabilityState>? editor = null,
    IOptionsEditor<OptionsMcpClients>? clients = null) : IAgentCapabilityService
{
    private readonly IReadOnlyList<IAgentCapabilitySource> _sources = sources.ToList();

    public async Task<AgentCapabilityManagementInfo> GetManagementInfoAsync(CancellationToken ct = default)
    {
        var draft = await editor.ReadForEditingAsync(ct);
        var profiles = await clients.ReadForEditingAsync(ct);
        var current = await stateStore.LoadAsync(ct);
        return await DescribeAsync(draft?.Value ?? current, current.Revision, ct) with
        {
            CapabilityRevision = draft?.Revision,
            ProfileRevision = profiles?.Revision
        };
    }

    private async Task<AgentCapabilityManagementInfo> DescribeAsync(AgentCapabilityState state, long generation, CancellationToken ct)
    {
        var snapshots = new List<(AgentCapabilityKind Kind, AgentCapabilitySourceSnapshot Snapshot)>();
        foreach (var source in _sources)
        {
            snapshots.Add((source.Kind, await source.GetSnapshotAsync(state, ct)));
        }

        ValidateUniqueEntries(snapshots);
        var skills = SelectEntries(snapshots, AgentCapabilityKind.Skill);
        var mcpEntries = SelectEntries(snapshots, AgentCapabilityKind.Mcp);
        var fileSkillSources = snapshots
            .SelectMany(static item => item.Snapshot.FileSkillSources)
            .ToList();

        return new AgentCapabilityManagementInfo(
            state.SkillsEnabled,
            state.McpEnabled,
            generation,
            skills,
            mcpEntries,
            fileSkillSources);
    }

    public async Task<IReadOnlyList<AgentCapabilityReferenceCandidate>> GetReferenceCandidatesAsync(
        string? query = null,
        CancellationToken ct = default)
    {
        var state = await stateStore.LoadAsync(ct);
        var management = await DescribeAsync(state, state.Revision, ct);
        return management.Entries
            .Select(static entry => entry.ToReferenceCandidate())
            .Where(candidate => Matches(candidate, query))
            .OrderByDescending(static candidate => candidate.IsEnabled)
            .ThenBy(static candidate => candidate.Kind)
            .ThenBy(static candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<OptionsWriteResult> SetCatalogEnabledAsync(
        AgentCapabilityKind kind,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        return editor.CommitAsync(expectedRevision, edit =>
        {
            if (!edit.Value.SetCatalogEnabled(kind, isEnabled)) return;
            if (kind == AgentCapabilityKind.Skill) edit.Set(x => x.SkillsEnabled, isEnabled);
            else edit.Set(x => x.McpEnabled, isEnabled);
        }, $"Update {kind} catalog", ct);
    }

    public Task<OptionsWriteResult> SetEntryEnabledAsync(
        AgentCapabilityKind kind,
        string name,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        return editor.CommitAsync(expectedRevision, edit =>
        {
            if (edit.Value.SetEntryEnabled(kind, name, isEnabled)) SaveEntries(edit, kind);
        }, $"Update {kind} entry {name}", ct);
    }

    public Task<OptionsWriteResult> SetSkillMcpServerEnabledAsync(
        string skillName,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        return editor.CommitAsync(expectedRevision, edit =>
        {
            if (edit.Value.SetSkillMcpServerEnabled(skillName, isEnabled))
                edit.Set(x => x.SkillMcpServers, edit.Value.SkillMcpServers);
        }, $"Update MCP exposure for skill {skillName}", ct);
    }

    public Task<OptionsWriteResult> RemoveEntryOverrideAsync(
        AgentCapabilityKind kind,
        string name,
        CancellationToken ct = default)
    {
        return editor.CommitAsync(null, edit =>
        {
            if (edit.Value.RemoveEntryOverride(kind, name)) SaveEntries(edit, kind);
        }, $"Remove {kind} override for {name}", ct);
    }

    private static void SaveEntries(IOptionsEdit<AgentCapabilityState> edit, AgentCapabilityKind kind)
    {
        if (kind == AgentCapabilityKind.Skill) edit.Set(x => x.SkillEntries, edit.Value.SkillEntries);
        else edit.Set(x => x.McpEntries, edit.Value.McpEntries);
    }

    public async Task<AgentCapabilityManagementInfo> RefreshAsync(CancellationToken ct = default)
    {
        foreach (var source in _sources)
        {
            await source.InvalidateAsync(ct);
        }

        return await GetManagementInfoAsync(ct);
    }

    private static IReadOnlyList<AgentCapabilityEntryInfo> SelectEntries(
        IEnumerable<(AgentCapabilityKind Kind, AgentCapabilitySourceSnapshot Snapshot)> snapshots,
        AgentCapabilityKind kind)
    {
        return snapshots
            .Where(item => item.Kind == kind)
            .SelectMany(static item => item.Snapshot.Entries)
            .OrderBy(static entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void ValidateUniqueEntries(
        IReadOnlyList<(AgentCapabilityKind Kind, AgentCapabilitySourceSnapshot Snapshot)> snapshots)
    {
        foreach (var (kind, snapshot) in snapshots)
        {
            if (snapshot.Entries.Any(entry => entry.Kind != kind))
            {
                throw new InvalidOperationException(
                    $"Capability source '{kind}' returned an entry owned by another catalog.");
            }
        }

        var duplicateKeys = snapshots
            .SelectMany(static item => item.Snapshot.Entries)
            .GroupBy(static entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (duplicateKeys.Count > 0)
        {
            throw new InvalidOperationException(
                "Agent capability entry keys must be unique: " + string.Join(", ", duplicateKeys) + ".");
        }
    }

    private static bool Matches(AgentCapabilityReferenceCandidate candidate, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var normalized = query.Trim();
        return Contains(candidate.Name, normalized)
               || Contains(candidate.Description, normalized)
               || candidate.ToolNames.Any(tool => Contains(tool, normalized))
               || Contains(candidate.Kind.ToString(), normalized);
    }

    private static bool Contains(string? text, string query)
    {
        return text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }
}
