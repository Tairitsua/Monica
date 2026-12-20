using Monica.Core.Configuration;
using Monica.AI.AgentCapabilities.Models;

namespace Monica.AI.AgentCapabilities.Abstractions;

/// <summary>
/// Coordinates capability snapshots and persisted runtime enablement state.
/// </summary>
public interface IAgentCapabilityService
{
    /// <summary>
    /// Gets a unified management snapshot using current enablement state and cached source discovery.
    /// Fails if any registered source cannot provide its snapshot.
    /// </summary>
    Task<AgentCapabilityManagementInfo> GetManagementInfoAsync(CancellationToken ct = default);

    /// <summary>
    /// Gets reference-completion candidates from all registered capability sources.
    /// </summary>
    Task<IReadOnlyList<AgentCapabilityReferenceCandidate>> GetReferenceCandidatesAsync(
        string? query = null,
        CancellationToken ct = default);

    /// <summary>
    /// Persists the global runtime switch without reading or invalidating capability sources.
    /// </summary>
    Task<OptionsWriteResult> SetCatalogEnabledAsync(
        AgentCapabilityKind kind,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default);

    /// <summary>
    /// Persists the runtime switch for one entry without reading or invalidating capability sources.
    /// </summary>
    Task<OptionsWriteResult> SetEntryEnabledAsync(
        AgentCapabilityKind kind,
        string name,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default);

    /// <summary>
    /// Persists whether a skill should be exposed as an MCP server on the next host startup.
    /// </summary>
    Task<OptionsWriteResult> SetSkillMcpServerEnabledAsync(
        string skillName,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default);

    /// <summary>
    /// Removes one persisted entry override without reading or invalidating capability sources.
    /// </summary>
    Task<OptionsWriteResult> RemoveEntryOverrideAsync(
        AgentCapabilityKind kind,
        string name,
        CancellationToken ct = default);

    /// <summary>
    /// Explicitly invalidates source caches and rebuilds the snapshot without writing enablement state
    /// or incrementing its revision.
    /// </summary>
    Task<AgentCapabilityManagementInfo> RefreshAsync(CancellationToken ct = default);
}
