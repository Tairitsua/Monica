using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Skills.AgentCapabilities.Abstractions;

/// <summary>
/// Contributes one independently registered capability catalog to agent management.
/// </summary>
/// <remarks>
/// Implementations must return a self-consistent snapshot for the supplied persisted state. Sources
/// are discovered through dependency injection, allowing Skills, MCP, and future capability modules
/// to remain optional additions to the core AI module.
/// </remarks>
public interface IAgentCapabilitySource
{
    /// <summary>
    /// Gets the capability catalog owned by this source.
    /// </summary>
    AgentCapabilityKind Kind { get; }

    /// <summary>
    /// Builds management metadata after applying the supplied runtime enablement state.
    /// </summary>
    /// <param name="state">Persisted capability state for the current host.</param>
    /// <param name="ct">Cancellation token for asynchronous source discovery.</param>
    Task<AgentCapabilitySourceSnapshot> GetSnapshotAsync(
        AgentCapabilityState state,
        CancellationToken ct = default);

    /// <summary>
    /// Invalidates cached discovery and runtime resources in preparation for an explicit refresh.
    /// </summary>
    /// <remarks>
    /// Stateless sources can use the default no-op implementation. Enablement is applied to each
    /// snapshot independently of discovery and does not trigger invalidation on a state write.
    /// </remarks>
    Task InvalidateAsync(CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }
}
