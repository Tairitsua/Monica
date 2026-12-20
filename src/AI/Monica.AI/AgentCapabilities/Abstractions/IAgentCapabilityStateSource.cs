using Monica.AI.AgentCapabilities.Models;

namespace Monica.AI.AgentCapabilities.Abstractions;

/// <summary>
/// Supplies detached runtime snapshots to chat and the MCP startup barrier.
/// </summary>
public interface IAgentCapabilityStateSource
{
    /// <summary>
    /// Reads the current runtime policy. Invalid or unreadable settings fail closed.
    /// </summary>
    Task<AgentCapabilityState> LoadAsync(CancellationToken ct = default);
}
