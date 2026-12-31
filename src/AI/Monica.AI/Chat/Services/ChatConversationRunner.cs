using System.Diagnostics;
using Monica.AI.Facades;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Monica.Core.Results;

namespace Monica.AI.Chat.Services;

/// <summary>Captures host context once per new turn. Approval continuations reuse that snapshot.</summary>
public interface IChatTurnContextSource
{
    /// <summary>Contributes context for this session without retaining page components.</summary>
    ValueTask<AIChatRuntimeContext> CaptureAsync(ChatSession session, AIChatRuntimeContext context, CancellationToken ct);
}

/// <summary>
/// Owns the single active generation in a scoped conversation workspace. Views subscribe and detach
/// independently. Only explicit stop, timeout or disposing the scope cancels a generation.
/// </summary>
public sealed class ChatConversationRunner(ChatSessionWorkspace workspace, ChatFacade chatFacade,
    IEnumerable<IChatTurnContextSource> sources) : IAsyncDisposable
{
    private CancellationTokenSource? _request;
    private TaskCompletionSource<bool>? _decision;
    private TaskCompletionSource? _finished;
    private bool _disposed;

    /// <summary>Raised for state changes and batched transcript updates.</summary>
    public event Action? Changed;
    /// <summary>Captured session, independent of view selection.</summary>
    public ChatSession? ActiveSession { get; private set; }
    /// <summary>True during generation, tool execution and approval.</summary>
    public bool IsRunning => _request is not null;
    /// <summary>Diagnostic for the latest request. Clear on dismissal.</summary>
    public string? Error { get; set; }
    /// <summary>The only actionable pending decision in this workspace.</summary>
    public ChatApprovalRequestEvent? PendingApproval { get; private set; }
    /// <summary>Use this token for transient approval views.</summary>
    public CancellationToken RequestToken => _request?.Token ?? new CancellationToken(true);

    /// <summary>Stops the active request, including a pending approval.</summary>
    public Task CancelAsync() => _request?.CancelAsync() ?? Task.CompletedTask;

    /// <summary>Resolves the displayed request once. A stale decision cannot resume a different call.</summary>
    public void Decide(ChatApprovalRequestEvent approval, bool approved)
    {
        if (!_disposed && ReferenceEquals(PendingApproval, approval)) _decision?.TrySetResult(approved);
    }

    /// <summary>Runs a serialized operation against the selected session. Zero timeout leaves the provider in control.</summary>
    public async Task RunAsync(Func<CancellationToken, Task> operation, int timeoutMs = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning || workspace.IsConflicted || workspace.HasLoadFailure) return;
        using var request = new CancellationTokenSource();
        if (timeoutMs > 0) request.CancelAfter(timeoutMs);
        _request = request;
        var finished = _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ActiveSession = workspace.CurrentSession;
        Error = null;
        try
        {
            Changed?.Invoke();
            await operation(request.Token);
        }
        catch (OperationCanceledException)
        {
            if (ActiveSession is { } session) _ = await chatFacade.CancelAsync(session, CancellationToken.None);
        }
        catch (Exception exception) { Error = exception.Message; }
        finally
        {
            try
            {
                if (ActiveSession is { } session) await workspace.SaveSessionAsync(session);
            }
            catch (Exception exception) { Error = exception.Message; }
            finally
            {
                _request = null;
                ActiveSession = null;
                finished.TrySetResult();
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Captures the page before consuming a new send, edit or retry stream.</summary>
    public async Task StartStreamAsync(ChatSession session, IAsyncEnumerable<Result<ChatStreamEvent>> stream, CancellationToken ct)
    {
        ActiveSession = session;
        var context = session.RuntimeContext;
        foreach (var source in sources) context = await source.CaptureAsync(session, context, ct);
        if (context != session.RuntimeContext)
        {
            var update = await chatFacade.UpdateRuntimeContextAsync(session, context);
            if (update.IsFailure()) { Error = update.Message; return; }
        }
        await ConsumeStreamAsync(session, stream, ct);
    }

    private async Task ConsumeStreamAsync(ChatSession session, IAsyncEnumerable<Result<ChatStreamEvent>> stream, CancellationToken ct)
    {
        var approvals = new Dictionary<string, ChatApprovalRequestEvent>(StringComparer.Ordinal);
        var paintClock = Stopwatch.StartNew();
        var checkpointClock = Stopwatch.StartNew();
        var checkpointed = false;
        var stepStatuses = new Dictionary<string, ChatExecutionStatus>(StringComparer.Ordinal);
        await foreach (var result in stream.WithCancellation(ct))
        {
            var error = result.WithoutData();
            var update = result.Data;
            if (result.IsFailure()) { Error = error.Message; return; }
            if (update is ChatApprovalRequestEvent request) approvals[request.ApprovalId] = request;
            var boundary = update is ChatApprovalRequestEvent;
            if (update is ChatStepChangedEvent changed)
            {
                boundary |= !stepStatuses.TryGetValue(changed.Step.Id, out var previous) || previous != changed.Step.Status;
                stepStatuses[changed.Step.Id] = changed.Step.Status;
            }
            // Await each checkpoint in the single stream consumer. Repeated partial events are coalesced,
            // while request/tool starts and terminal states become durable before presentation continues.
            if (!checkpointed || boundary || checkpointClock.ElapsedMilliseconds >= 1500)
            {
                await workspace.SaveSessionAsync(session, ct);
                checkpointed = true;
                checkpointClock.Restart();
                if (workspace.IsConflicted) await CancelAsync();
                ct.ThrowIfCancellationRequested();
            }
            // Stream facts are already owned by the session. Batch only presentation invalidation.
            if (paintClock.ElapsedMilliseconds >= 40 || update is ChatCompletedEvent or ChatApprovalRequestEvent)
            {
                Changed?.Invoke();
                paintClock.Restart();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (approvals.Count == 0 || _disposed) return;

        var decisions = new List<ChatApprovalDecision>(approvals.Count);
        foreach (var approval in approvals.Values)
        {
            ct.ThrowIfCancellationRequested();
            var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _decision = decision;
            PendingApproval = approval;
            Changed?.Invoke();
            try
            {
                var approved = await decision.Task.WaitAsync(ct);
                decisions.Add(new(approval.ApprovalId, approved, approved ? "Approved by the user" : "Rejected by the user"));
            }
            finally
            {
                _decision = null;
                PendingApproval = null;
                Changed?.Invoke();
            }
        }
        ct.ThrowIfCancellationRequested();
        if (!_disposed)
            await ConsumeStreamAsync(session, chatFacade.ContinueApprovalsAsync(session, decisions, ct), ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Changed = null;
        var completion = _finished?.Task;
        await CancelAsync();
        if (completion is not null) await completion;
    }
}
