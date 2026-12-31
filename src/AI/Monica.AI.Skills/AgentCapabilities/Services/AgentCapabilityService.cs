using Monica.AI.Skills.Internal;
using Monica.Core.Configuration;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Skills.AgentCapabilities.Services;

internal delegate Task<OptionsRevision?> ReadProfileRevision(CancellationToken ct);

internal sealed class AgentCapabilityService(
    IAgentCapabilityStateSource stateStore,
    IEnumerable<IAgentCapabilitySource> sources,
    IOptionsEditor<AgentCapabilityState>? editor = null,
    ReadProfileRevision? readProfileRevision = null,
    Publication? assistant = null) : IAgentCapabilityService
{
    private readonly IReadOnlyList<IAgentCapabilitySource> _sources = sources.ToList();

    public async Task<AgentCapabilityManagementInfo> GetManagementInfoAsync(CancellationToken ct = default)
    {
        var draft = await editor.ReadForEditingAsync(ct);
        var revision = readProfileRevision is null ? null : await readProfileRevision(ct);
        var current = await stateStore.LoadAsync(ct);
        var state = draft?.Value ?? current;
        var snapshots = await ReadSourcesAsync(state, ct);
        var skills = SelectEntries(snapshots, AgentCapabilityKind.Skill);
        var mcpEntries = SelectEntries(snapshots, AgentCapabilityKind.Mcp);
        var fileSkillSources = snapshots
            .SelectMany(static item => item.Snapshot.FileSkillSources)
            .ToList();

        return new AgentCapabilityManagementInfo(
            state.SkillsEnabled,
            state.McpEnabled,
            current.Revision,
            skills,
            mcpEntries,
            fileSkillSources)
        {
            CapabilityRevision = draft?.Revision,
            ProfileRevision = revision,
            NativeTools = assistant?.Tools.Select(tool => new AssistantToolInfo(
                tool.Entry.Id, tool.Entry.Name, tool.SkillName, tool.Entry.Description,
                ScopedTool.Enabled(state, null, tool.SkillName),
                tool.Entry.InputSchema, tool.Entry.OutputSchema)).ToArray() ?? []
        };
    }

    private async Task<IReadOnlyList<(AgentCapabilityKind Kind, AgentCapabilitySourceSnapshot Snapshot)>> ReadSourcesAsync(
        AgentCapabilityState state, CancellationToken ct, AgentCapabilityKind? kind = null)
    {
        var snapshots = new List<(AgentCapabilityKind Kind, AgentCapabilitySourceSnapshot Snapshot)>();
        foreach (var source in _sources)
        {
            if (kind is not null && source.Kind != kind) continue;
            snapshots.Add((source.Kind, await source.GetSnapshotAsync(state, ct)));
        }

        ValidateUniqueEntries(snapshots);
        return snapshots;
    }

    public async Task<IReadOnlyList<AgentCapabilityReferenceCandidate>> GetReferenceCandidatesAsync(
        AgentCapabilityKind? kind, CancellationToken ct = default)
    {
        var state = await stateStore.LoadAsync(ct);
        var snapshots = await ReadSourcesAsync(state, ct, kind);
        return snapshots.SelectMany(static item => item.Snapshot.Entries)
            .Where(static entry => entry.IsEnabled)
            .OrderBy(static entry => entry.Kind)
            .ThenBy(static entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static entry => new AgentCapabilityReferenceCandidate(
                entry.Kind, entry.Name, entry.Description, entry.Tools.Select(static tool => tool.Name).ToArray()))
            .ToArray();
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
}
