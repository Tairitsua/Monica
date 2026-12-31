using Monica.AI.Skills.AgentCapabilities.Models;

namespace Monica.AI.Services.Support;

/// <summary>
/// Construction inputs used when building a chat agent.
/// </summary>
public sealed class AIChatAgentCreateContext
{
    /// <summary>
    /// System instructions to apply to the agent.
    /// </summary>
    public string? Instructions { get; init; }

    /// <summary>Turn-scoped host inputs captured before agent composition.</summary>
    public AIChatRuntimeContext RuntimeContext { get; init; } = AIChatRuntimeContext.Empty;

    internal ChatToolMenu? Menu { get; init; }
    internal ChatTurnAccess Access { get; init; } = new();

    /// <summary>
    /// Persisted capability state used when the agent is created.
    /// </summary>
    public required AgentCapabilityState CapabilityState { get; init; }
}
