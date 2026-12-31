using System.Diagnostics;
using Monica.AI.Chat.Models;
using Monica.AI.Facades;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Monica.Core.Results;

namespace Monica.AI.Chat.Services;

/// <summary>Captures host context once per new turn. Approval continuations reuse that snapshot.</summary>
public interface IChatTurnContextSource
{
    /// <summary>Contributes context for this session without retaining page components.</summary>
    ValueTask<AIChatRuntimeContext> CaptureAsync(ChatSession session, AIChatRuntimeContext context, CancellationToken ct);

    /// <summary>
    /// Optionally identify the captured object in this completed turn's redacted tool results.
    /// Return a link naming the supporting step, or null. Explicit tool links take precedence.
    /// </summary>
    ValueTask<ChatDestinationLink?> FindEvidenceAsync(AIChatRuntimeContext context,
        IReadOnlyList<ChatExecutionStep> steps, CancellationToken ct) => ValueTask.FromResult<ChatDestinationLink?>(null);
}

/// <summary>
/// Owns the single active generation in a scoped conversation workspace. Views subscribe and detach
/// independently. Only explicit stop, timeout or disposing the scope cancels a generation.
/// </summary>
/// <remarks>Initialize <see cref="ChatSessionWorkspace"/> first. Commands run on the owning circuit and
/// are ignored while busy, before initialization or when history needs a reload.</remarks>
public sealed class ChatConversationRunner(ChatSessionWorkspace workspace, ChatFacade chatFacade,
    IEnumerable<IChatTurnContextSource> sources) : IAsyncDisposable
{
    private CancellationTokenSource? _request;
    private TaskCompletionSource<ChatApprovalChoice>? _decision;
    private TaskCompletionSource? _finished;
    private bool _disposed;

    /// <summary>Raised for state changes and batched transcript updates.</summary>
    public event Action? Changed;
    /// <summary>Captured session, independent of view selection.</summary>
    public ChatSession? ActiveSession { get; private set; }
    /// <summary>True during session creation, generation, tool execution, approval or compaction.</summary>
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
    public void Decide(ChatApprovalRequestEvent approval, ChatApprovalChoice choice)
    {
        if (!_disposed && ReferenceEquals(PendingApproval, approval) &&
            (choice is ChatApprovalChoice.AllowOnce or ChatApprovalChoice.Reject ||
             choice == ChatApprovalChoice.AllowForSession && approval.Grant is not null))
            _decision?.TrySetResult(choice);
    }

    /// <summary>Creates, selects and saves a conversation in the initialized workspace. Returns null on failure or when busy.</summary>
    public async Task<ChatSession?> CreateSessionAsync(ChatSessionDefaults defaults, CancellationToken ct = default)
    {
        ChatSession? created = null;
        await RunAsync(async token => created = await CreateSessionCoreAsync(defaults, token), ct: ct);
        return created;
    }

    private async Task<ChatSession?> CreateSessionCoreAsync(ChatSessionDefaults defaults, CancellationToken ct)
    {
        var result = await chatFacade.CreateSessionAsync(defaults.ProviderId, defaults.ModelName, defaults.SystemPrompt,
            title: defaults.Title, ct: ct);
        if (result.IsFailure() || result.Data is not { } session)
        {
            Error = result.WithoutData().Message;
            return null;
        }
        if (ct.IsCancellationRequested)
        {
            await session.DisposeAsync();
            return null;
        }
        try
        {
            if (defaults.AccessMode is { } mode) session.SetAccessMode(mode);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
        await workspace.AddSessionAsync(session, ct);
        return workspace.IsConflicted ? null : session;
    }

    /// <summary>Sends text followed by staged attachments. Creates a session only if the initialized workspace has none.</summary>
    /// <param name="message">Composer text. Whitespace alone requires an attachment.</param>
    /// <param name="defaults">Used only for a new session. Existing settings are preserved.</param>
    /// <param name="attachments">Already persisted references in display order, copied before any asynchronous work.</param>
    /// <param name="onAccepted">Called once after authorization and validation, when the new turn owns the submitted input.</param>
    /// <param name="timeoutMs">Maximum duration including approvals. Zero leaves the provider in control.</param>
    public Task SendAsync(string message, ChatSessionDefaults defaults, IReadOnlyList<ChatAttachmentReference>? attachments = null,
        Action? onAccepted = null, int timeoutMs = 0)
    {
        var text = message.Trim();
        if (text.Length == 0 && attachments is not { Count: > 0 }) return Task.CompletedTask;
        var parts = new List<ChatContentPart>();
        if (text.Length > 0) parts.Add(ChatContentPart.FromText(text));
        if (attachments is not null) parts.AddRange(attachments.Select(ChatContentPart.FromAttachment));
        var input = new ChatUserInput { Parts = parts };
        return RunAsync(async ct =>
        {
            var session = workspace.CurrentSession ?? await CreateSessionCoreAsync(defaults, ct);
            if (session is null) return;
            ActiveSession = session;
            ct.ThrowIfCancellationRequested();
            if (session.Turns.Count == 0)
            {
                var title = text.Length > 0 ? text : input.Parts[0].Attachment!.FileName;
                var renamed = await chatFacade.RenameAsync(session, FirstTitle(title));
                if (renamed.IsFailure()) { Error = renamed.Message; return; }
            }
            await StartStreamAsync(session, chatFacade.SendMessageStreamingAsync(session, input, onAccepted, ct), ct);
        }, timeoutMs);
    }

    private static string FirstTitle(string text)
    {
        const int limit = 50;
        if (text.Length <= limit) return text;
        var length = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..length] + "...";
    }

    /// <summary>Edits a user turn and regenerates its branch. Zero timeout uses the provider default.</summary>
    public Task EditAsync(string messageId, string newContent, int timeoutMs = 0) =>
        RunSelectedAsync((session, ct) =>
            StartStreamAsync(session, chatFacade.EditMessageAsync(session, messageId, newContent, ct), ct), timeoutMs);

    /// <summary>Regenerates a turn with the current settings. Zero timeout uses the provider default.</summary>
    public Task RetryAsync(string messageId, int timeoutMs = 0) =>
        RunSelectedAsync((session, ct) =>
            StartStreamAsync(session, chatFacade.RetryMessageAsync(session, messageId, ct), ct), timeoutMs);

    /// <summary>Compacts the selected session and saves the result. Returns null when unavailable or unsuccessful.</summary>
    public async Task<ChatCompactionResult?> CompactAsync(int timeoutMs = 0)
    {
        ChatCompactionResult? compacted = null;
        await RunSelectedAsync(async (session, ct) =>
        {
            var result = await chatFacade.CompactAsync(session, ct);
            if (result.IsFailure()) Error = result.WithoutData().Message;
            else compacted = result.Data;
        }, timeoutMs);
        return compacted;
    }

    private Task RunSelectedAsync(Func<ChatSession, CancellationToken, Task> operation, int timeoutMs) =>
        RunAsync(ct =>
        {
            ActiveSession = workspace.CurrentSession;
            return ActiveSession is { } session ? operation(session, ct) : Task.CompletedTask;
        }, timeoutMs);

    private async Task RunAsync(Func<CancellationToken, Task> operation, int timeoutMs = 0, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning || !workspace.IsInitialized || workspace.IsConflicted || workspace.HasLoadFailure) return;
        using var request = ct.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(ct) : new CancellationTokenSource();
        if (timeoutMs > 0) request.CancelAfter(timeoutMs);
        _request = request;
        var finished = _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Error = null;
        try
        {
            Changed?.Invoke();
            request.Token.ThrowIfCancellationRequested();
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

    private async Task StartStreamAsync(ChatSession session, IAsyncEnumerable<Result<ChatStreamEvent>> stream,
        CancellationToken ct)
    {
        var context = session.RuntimeContext;
        foreach (var source in sources) context = await source.CaptureAsync(session, context, ct);
        if (context != session.RuntimeContext)
        {
            var update = await chatFacade.UpdateRuntimeContextAsync(session, context);
            if (update.IsFailure()) { Error = update.Message; return; }
        }
        ct.ThrowIfCancellationRequested();
        while (await ConsumeStreamAsync(session, stream, ct) is { } decisions)
            stream = chatFacade.ContinueApprovalsAsync(session, decisions, ct);
    }

    // A model may answer without calling the citation tool. Attach evidence only to the actual
    // successful step from this turn, before the final save. Never infer a target from prose.
    private async ValueTask AttachEvidenceAsync(ChatSession session, CancellationToken ct)
    {
        if (session.Turns.LastOrDefault() is not { Status: ChatExecutionStatus.Completed } turn) return;
        var steps = turn.Steps;
        if (steps.Any(step => step.Tool?.Link is not null) ||
            !steps.Any(step => step is { Status: ChatExecutionStatus.Completed, Tool.Result: not null })) return;
        foreach (var source in sources)
        {
            var link = await source.FindEvidenceAsync(session.RuntimeContext, steps, ct);
            if (link?.SourceStepId is not { } id || steps.FirstOrDefault(step => step.Id == id) is not
                { Status: ChatExecutionStatus.Completed, Tool: { Result: not null } tool } observation) continue;
            session.SetStep(observation with { Tool = tool with { Link = link } });
            break;
        }
    }

    private async Task<List<ChatApprovalDecision>?> ConsumeStreamAsync(ChatSession session, IAsyncEnumerable<Result<ChatStreamEvent>> stream, CancellationToken ct)
    {
        var approvals = new Dictionary<string, ChatApprovalRequestEvent>(StringComparer.Ordinal);
        var paintClock = Stopwatch.StartNew();
        var checkpointClock = Stopwatch.StartNew();
        var checkpointed = false;
        var stepStatuses = new Dictionary<string, ChatExecutionStatus>(StringComparer.Ordinal);
        await foreach (var result in stream.WithCancellation(ct))
        {
            if (result.IsFailure()) { Error = result.WithoutData().Message; return null; }
            var update = result.Data;
            if (update is ChatApprovalRequestEvent request) approvals[request.ApprovalId] = request;
            if (update is ChatCompletedEvent { WasCancelled: false, AwaitingApproval: false })
                await AttachEvidenceAsync(session, ct);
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
        if (approvals.Count == 0 || _disposed) return null;

        var decisions = new List<ChatApprovalDecision>(approvals.Count);
        foreach (var approval in approvals.Values)
        {
            ct.ThrowIfCancellationRequested();
            var decision = new TaskCompletionSource<ChatApprovalChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            _decision = decision;
            PendingApproval = approval;
            Changed?.Invoke();
            try
            {
                var choice = await decision.Task.WaitAsync(ct);
                decisions.Add(new(approval.ApprovalId, choice,
                    choice == ChatApprovalChoice.Reject ? "Rejected by the user" : "Approved by the user"));
            }
            finally
            {
                _decision = null;
                PendingApproval = null;
                Changed?.Invoke();
            }
        }
        ct.ThrowIfCancellationRequested();
        return decisions;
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
