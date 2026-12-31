using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.Services;

namespace Monica.AI.Services.Support;

/// <summary>Frozen at turn composition, before discovery. Never authorize a function by its display name alone.</summary>
internal sealed class ChatTurnAccess(ChatSession? session = null)
{
    private readonly IReadOnlyList<ChatToolGrant> _grants = session?.ToolGrants ?? [];
    private readonly bool _canDelegate = session?.MaximumAccess == ChatAccessMode.FullAccess;
    private readonly Dictionary<string, ChatToolGrant?> _confirmation = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ChatApprovalSource> _automatic = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string CallId, string Name), ChatApprovalSource> _decisions = new();

    internal ChatAccessMode Mode { get; } = session?.AccessMode ?? ChatAccessMode.Default;

    internal AIFunction? Admit(PublishedTool tool, ChatToolDecision decision)
    {
        var entry = tool.Entry;
        if (decision == ChatToolDecision.Deny || Mode == ChatAccessMode.ReadOnly && entry.ReadOnly != true)
            return null;
        if (decision == ChatToolDecision.Allow) return tool.Function;

        ChatToolGrant? grant = null;
        if (_canDelegate && Mode != ChatAccessMode.ReadOnly && decision == ChatToolDecision.ConfirmUnlessGranted)
        {
            grant = new(entry.Origin, entry.Id, entry.Name);
            if (Mode == ChatAccessMode.FullAccess || _grants.Contains(grant))
            {
                _automatic.Add(entry.Name, Mode == ChatAccessMode.FullAccess
                    ? ChatApprovalSource.FullAccess : ChatApprovalSource.Session);
                return tool.Function;
            }
        }
        return RequireApproval(tool.Function, grant);
    }

    internal AIFunction RequireApproval(AIFunction function, ChatToolGrant? grant = null)
    {
        _confirmation.Add(function.Name, grant);
        return function is ApprovalRequiredAIFunction ? function : new ApprovalRequiredAIFunction(function);
    }

    internal bool RequiresDecision(string name) => _confirmation.ContainsKey(name);
    internal ChatToolGrant? GrantFor(string name) => _confirmation.GetValueOrDefault(name);

    internal void Approve(FunctionCallContent call, ChatApprovalChoice choice) =>
        _decisions[(call.CallId, call.Name)] = choice == ChatApprovalChoice.AllowForSession
            ? ChatApprovalSource.Granted : ChatApprovalSource.Once;

    internal ChatApprovalSource? BeginInvocation(FunctionCallContent call)
    {
        if (_decisions.TryRemove((call.CallId, call.Name), out var decision)) return decision;
        return _automatic.TryGetValue(call.Name, out var source) ? source : null;
    }

    // The SDK may still be collecting other decisions. Only a successful invocation earns a grant,
    // so stopping or rejecting a queued batch cannot silently change access for the next turn.
    internal void Remember(string name)
    {
        if (GrantFor(name) is { } grant) session!.Remember(grant);
    }
}
