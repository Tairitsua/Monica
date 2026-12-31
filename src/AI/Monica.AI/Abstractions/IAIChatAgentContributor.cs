using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Services.Support;
using Monica.AI.Chat.Models;

namespace Monica.AI.Abstractions;

/// <summary>
/// Contributes optional instructions, tools, or context providers when a Monica chat agent is composed.
/// </summary>
/// <remarks>
/// Implementations are registered as singleton services and must not retain the per-agent
/// <see cref="AIChatAgentContributionContext"/> instance after the call completes.
/// </remarks>
public interface IAIChatAgentContributor
{
    /// <summary>
    /// Adds this contributor's capabilities to one agent composition.
    /// </summary>
    /// <param name="context">The current composition context.</param>
    /// <param name="cancellationToken">Cancellation token for asynchronous discovery.</param>
    ValueTask ContributeAsync(
        AIChatAgentContributionContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Mutable composition surface shared with <see cref="IAIChatAgentContributor"/> implementations.
/// </summary>
public sealed class AIChatAgentContributionContext
{
    private readonly AIChatAgentBuilder _builder;

    internal AIChatAgentContributionContext(
        AIChatAgentBuilder builder,
        AgentCapabilityState capabilityState, AIChatRuntimeContext? runtimeContext = null, ChatToolMenu? menu = null,
        ChatTurnAccess? access = null)
    {
        _builder = builder;
        CapabilityState = capabilityState;
        RuntimeContext = runtimeContext ?? AIChatRuntimeContext.Empty;
        Menu = menu;
        Access = access ?? new();
    }

    /// <summary>
    /// Gets the persisted capability state used for this agent instance.
    /// </summary>
    public AgentCapabilityState CapabilityState { get; }

    /// <summary>Immutable host inputs for this composition only. Never retain them in the contributor.</summary>
    public AIChatRuntimeContext RuntimeContext { get; }

    internal ChatToolMenu? Menu { get; }
    internal ChatTurnAccess Access { get; }

    /// <summary>Immutable access selection captured for this turn, including approval continuations.</summary>
    public ChatAccessMode AccessMode => Access.Mode;

    internal void AddSkillsProvider(AgentSkillsProvider provider, Func<FunctionCallContent, bool> canAutoApproveScript)
        => _builder.AddSkillsProvider(provider, canAutoApproveScript);

    /// <summary>
    /// Adds a context provider and transfers its lifetime to the composed agent runtime.
    /// </summary>
    public void AddContextProvider(AIContextProvider provider) => _builder.AddContextProvider(provider);

    /// <summary>
    /// Adds unclassified tools to ordinary turns. These tools are unavailable in read-only mode.
    /// </summary>
    public void AddTools(IEnumerable<AITool> tools)
    {
        if (AccessMode != ChatAccessMode.ReadOnly) _builder.AddTools(tools);
    }

    /// <summary>Contributes functions known by the host to have no write or execution effects.</summary>
    public void AddReadOnlyTools(IEnumerable<AITool> tools) => _builder.AddTools(tools);

    /// <summary>
    /// Appends additional system instructions separated from existing instructions by a blank line.
    /// </summary>
    public void AppendInstructions(string instructions) => _builder.AppendInstructions(instructions);

    /// <summary>
    /// Adds a narrowly scoped rule that auto-approves trusted calls using the tool and agent run context.
    /// Rules must return <see langword="false"/> for calls they do not own so later rules and user approval still apply.
    /// </summary>
    public void AddToolAutoApprovalRule(Func<ToolAutoApprovalRuleContext, ValueTask<bool>> rule)
        => _builder.AddToolAutoApprovalRule(rule);
}
