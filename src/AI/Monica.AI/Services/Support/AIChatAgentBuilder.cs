using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Monica.AI.Chat.Models;

namespace Monica.AI.Services.Support;

/// <summary>
/// Mutable builder used to compose chat agent construction options.
/// </summary>
internal sealed class AIChatAgentBuilder(string? instructions)
{
    private readonly List<AIContextProvider> _contextProviders = [];
    private readonly List<IDisposable> _ownedResources = [];
    private readonly List<AITool> _tools = [];
    private AgentSkillsProvider? _skills;
    private Func<FunctionCallContent, bool>? _canAutoApproveScript;

    private readonly List<Func<ToolAutoApprovalRuleContext, ValueTask<bool>>> _toolAutoApprovalRules = [];
    private readonly List<string> _instructions = string.IsNullOrWhiteSpace(instructions)
        ? []
        : [instructions];

    /// <summary>
    /// System instructions for the agent.
    /// </summary>
    public string? Instructions => _instructions.Count > 0
        ? string.Join(Environment.NewLine + Environment.NewLine, _instructions)
        : null;

    internal void AddSkillsProvider(AgentSkillsProvider provider, Func<FunctionCallContent, bool> canAutoApproveScript)
    {
        _skills = provider;
        _canAutoApproveScript = canAutoApproveScript;
        _ownedResources.Add(provider);
    }

    /// <summary>
    /// Add an AI context provider to the agent.
    /// </summary>
    public void AddContextProvider(AIContextProvider contextProvider)
    {
        ArgumentNullException.ThrowIfNull(contextProvider);
        _contextProviders.Add(contextProvider);
        if (contextProvider is IDisposable disposable)
        {
            _ownedResources.Add(disposable);
        }
    }

    /// <summary>
    /// Add tools that should be available for the whole agent lifetime.
    /// </summary>
    public void AddTools(IEnumerable<AITool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools.AddRange(tools);
    }

    /// <summary>
    /// Append additional system instructions to the agent.
    /// </summary>
    public void AppendInstructions(string instructionsText)
    {
        if (string.IsNullOrWhiteSpace(instructionsText))
        {
            return;
        }

        _instructions.Add(instructionsText);
    }

    /// <summary>Adds a rule that may automatically approve a trusted tool invocation.</summary>
    public void AddToolAutoApprovalRule(Func<ToolAutoApprovalRuleContext, ValueTask<bool>> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _toolAutoApprovalRules.Add(rule);
    }

    /// <summary>
    /// Build the final agent options.
    /// </summary>
    public ChatClientAgentOptions BuildOptions(ChatTurnAccess access)
    {
        // Providers can add executable functions after static composition. Keep their instructions
        // and messages, but only explicitly admitted functions survive a read-only turn.
        if (access.Mode == ChatAccessMode.ReadOnly && _contextProviders.Count > 0)
            _contextProviders.Add(new ReadOnlyTools(_tools));
        if (_skills is not null) _contextProviders.Add(_skills);
        return new ChatClientAgentOptions
        {
            // Monica owns durable history; provider-side conversation handles must not control replay.
            ChatHistoryProvider = new InMemoryChatHistoryProvider(),
            // Preserve complete tool-loop messages after each provider call, including interrupted runs.
            RequirePerServiceCallChatHistoryPersistence = true,
            ChatOptions = string.IsNullOrWhiteSpace(Instructions) && _tools.Count == 0
                ? null
                : new ChatOptions
                {
                    Instructions = Instructions,
                    Tools = _tools.Count > 0 ? [.. _tools] : null
                },
            AIContextProviders = _contextProviders.Count > 0 ? [.. _contextProviders] : null
        };
    }

    /// <summary>
    /// Gets disposable resources whose ownership transfers to the completed agent runtime.
    /// </summary>
    internal IReadOnlyList<IDisposable> GetOwnedResources() => _ownedResources;

    internal IReadOnlyList<Func<ToolAutoApprovalRuleContext, ValueTask<bool>>> GetToolAutoApprovalRules(ChatTurnAccess access)
    {
        return _toolAutoApprovalRules.Count == 0 && _skills is null ? [] : [EvaluateAsync];

        async ValueTask<bool> EvaluateAsync(ToolAutoApprovalRuleContext context)
        {
            var call = context.FunctionCallContent;
            if (access.RequiresDecision(call.Name)) return false;
            if (_canAutoApproveScript is not null && call.Name == AgentSkillsProvider.RunSkillScriptToolName)
                return _canAutoApproveScript(call);
            foreach (var rule in _toolAutoApprovalRules)
                if (await rule(context)) return true;
            return false;
        }
    }

    private sealed class ReadOnlyTools(List<AITool> tools) : AIContextProvider
    {
        private readonly HashSet<AITool> _allowed = new(tools, ReferenceEqualityComparer.Instance);

        protected override ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
        {
            var current = context.AIContext;
            current.Tools = current.Tools?.Where(_allowed.Contains).ToArray();
            return ValueTask.FromResult(current);
        }
    }
}
