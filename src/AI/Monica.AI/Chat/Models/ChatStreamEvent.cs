namespace Monica.AI.Chat.Models;

/// <summary>
/// Base type for Monica-owned chat streaming events. Consumers do not depend on Agent Framework
/// update types and can evolve independently of SDK changes.
/// </summary>
public abstract record ChatStreamEvent;

/// <summary>Incremental assistant text.</summary>
public sealed record ChatTextDeltaEvent(string Text) : ChatStreamEvent;

/// <summary>Incremental model reasoning text.</summary>
public sealed record ChatReasoningDeltaEvent(string Text) : ChatStreamEvent;

/// <summary>A newly started or updated execution step; consumers replace its previous revision by ID.</summary>
public sealed record ChatStepChangedEvent(ChatExecutionStep Step) : ChatStreamEvent;

/// <summary>Updated measured and estimated context occupancy.</summary>
public sealed record ChatContextChangedEvent(ChatContextUsage Usage) : ChatStreamEvent;

/// <summary>Lifecycle event for one tool invocation.</summary>
public sealed record ChatToolEvent(
    string ToolName,
    string CallId,
    ChatToolEventStatus Status,
    string? Arguments,
    string? Result,
    string? Error) : ChatStreamEvent;

/// <summary>A decision for one pending function call. Supply one decision per request in the batch.</summary>
public sealed record ChatApprovalDecision(string ApprovalId, ChatApprovalChoice Choice, string? Reason = null);

/// <summary>Origin of an external skill script. Missing names stay unknown when the call omits them.</summary>
public sealed record ChatSkillScriptSource(string? SkillName, string? ScriptName);

/// <summary>Requests a decision on one tool call. Only the session holds the executable call.</summary>
/// <param name="ApprovalId">Opaque, single-use identifier for the decision in this session.</param>
/// <param name="ToolName">Actual function requested by the model, including the script runner for skill scripts.</param>
/// <param name="CallId">Tool call identifier for correlation with the execution record.</param>
/// <param name="Arguments">Redacted JSON for inspection. Never reconstruct a call from this preview.</param>
/// <param name="SkillScript">Additional origin for the skill script runner. Null for ordinary tools.</param>
public sealed record ChatApprovalRequestEvent(
    string ApprovalId,
    string ToolName,
    string CallId,
    string Arguments,
    ChatSkillScriptSource? SkillScript = null) : ChatStreamEvent
{
    /// <summary>Only a call with an eligible, server-issued identity can be remembered.</summary>
    public ChatToolGrant? Grant { get; init; }
}

/// <summary>Signals that the current stream ended successfully or was cancelled normally.</summary>
public sealed record ChatCompletedEvent(bool WasCancelled, bool AwaitingApproval) : ChatStreamEvent;

/// <summary>Tool invocation phase represented by a <see cref="ChatToolEvent"/>.</summary>
public enum ChatToolEventStatus
{
    /// <summary>The tool invocation started.</summary>
    Started,

    /// <summary>The tool invocation completed successfully.</summary>
    Completed,

    /// <summary>The tool invocation failed.</summary>
    Failed,

    /// <summary>The tool invocation was cancelled.</summary>
    Cancelled
}
