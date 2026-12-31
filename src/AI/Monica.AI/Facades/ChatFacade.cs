using Monica.Core.Authorization;
using Monica.Core.Identity;
using Monica.Modules;
using System.Runtime.CompilerServices;
using Monica.AI.Abstractions;
using Monica.AI.Chat.Abstractions;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Models;
using Monica.AI.Services;
using Monica.AI.Services.Support;
using Monica.Core.Results;

namespace Monica.AI.Facades;

/// <summary>Scoped host/UI boundary for isolated conversations, streaming execution, and context controls.</summary>
/// <remarks>Caller or session cancellation stops generation. A provider that cancels independently
/// ends the stream with a failure result and marks the turn and model request as failed.</remarks>
public sealed class ChatFacade
{
    private readonly AIChatService _chatService;
    private readonly IAIProviderFactory _providerFactory;
    private readonly IChatHistoryPartitionResolver _partitionResolver;

    private readonly IPermissionAuthorizer authorizer;

    private readonly ICallerPrincipalResolver _caller;
    private readonly CallerPrincipalScope _principalScope;

    internal ChatFacade(
        IPermissionAuthorizer authorizer,
        AIChatService chatService, IAIProviderFactory providerFactory,
        IChatHistoryPartitionResolver partitionResolver, ICallerPrincipalResolver caller, CallerPrincipalScope principalScope)
    {
        this.authorizer = authorizer;
        _caller = caller;
        _principalScope = principalScope;
        _chatService = chatService;
        _providerFactory = providerFactory;
        _partitionResolver = partitionResolver;
    }

    /// <summary>Current host-shared provider metadata, excluding credentials.</summary>
    public async Task<Result<IReadOnlyList<AIProviderInfo>>> GetProvidersAsync()
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<AIProviderInfo>>();

        return ProviderFacade.ReadProviders(_providerFactory);
    }
    /// <summary>Current host default provider metadata.</summary>
    public async Task<Result<AIProviderInfo?>> GetDefaultProviderAsync()
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure<AIProviderInfo?>();

        try
        {
            var provider = _providerFactory.GetDefaultProviderInfo();
            return Result.Success<AIProviderInfo?>(provider is null ? null : ProviderFacade.PublicInfo(provider));
        }
        catch (Exception)
        {
            return Result.Failure<AIProviderInfo?>("Provider discovery failed.");
        }
    }

    /// <summary>Changes choices for the next new turn without mutating an in-flight request.</summary>
    public async Task<Result> UpdateSettingsAsync(ChatSession session, ChatSessionSettings settings)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure();

        return Apply(() => _chatService.UpdateSettings(session, settings));
    }

    /// <summary>Changes the conversation display title.</summary>
    public async Task<Result> RenameAsync(ChatSession session, string title)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure();

        return Apply(() => session.Rename(title));
    }

    /// <summary>Changes runtime tool context for subsequent execution.</summary>
    public async Task<Result> UpdateRuntimeContextAsync(ChatSession session, AIChatRuntimeContext runtimeContext)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure();

        return Apply(() => session.SetRuntimeContext(runtimeContext));
    }

    /// <summary>Creates an isolated conversation with choices applied when its first turn begins.</summary>
    public async Task<Result<ChatSession>> CreateSessionAsync(string? providerId = null, string? modelName = null,
        string? systemPrompt = null, AIChatRuntimeContext? runtimeContext = null, string? reasoningLevel = null,
        string? title = null, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ChatSession>();

        try
        {
            var partition = await _partitionResolver.ResolveAsync(ct);
            var session = await _chatService.CreateSessionAsync(providerId, modelName, systemPrompt, runtimeContext, reasoningLevel, title, ct);
            session.BindPartition(partition);
            return Result.Success(session);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Result.Failure<ChatSession>("Chat operation failed."); }
    }

    /// <summary>Sends plain text and returns ordered Monica-owned stream events.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> SendMessageStreamingAsync(ChatSession session, string message, CancellationToken ct = default)
        => SendMessageStreamingAsync(session, ChatUserInput.FromText(message), ct);

    /// <summary>Sends ordered text and persisted attachments after verifying current conversation ownership.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> SendMessageStreamingAsync(ChatSession session, ChatUserInput input, CancellationToken ct = default)
        => ProcessAsync(session, () => _chatService.SendMessageStreamingAsync(session, input, ct), ct);

    /// <summary>Edits a user turn, discards its following branch, and generates a new response.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> EditMessageAsync(ChatSession session, string messageId, string newContent, CancellationToken ct = default)
        => ProcessAsync(session, () => _chatService.SendMessageStreamingAsync(session, session.RewindForEdit(messageId, newContent), ct), ct);

    /// <summary>Retries a turn with its original text and attachment references under the current settings.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> RetryMessageAsync(ChatSession session, string messageId, CancellationToken ct = default)
        => ProcessAsync(session, () => _chatService.SendMessageStreamingAsync(session, session.RewindForRetry(messageId), ct), ct);

    /// <summary>Continues the original run after an approval decision; opaque SDK objects remain private.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> ContinueApprovalAsync(ChatSession session, string approvalId,
        bool approved, string? reason = null, CancellationToken ct = default)
        => ContinueApprovalsAsync(session, [new(approvalId, approved, reason)], ct);

    /// <summary>Resumes a batch of parallel calls only after every pending request has a decision.</summary>
    public IAsyncEnumerable<Result<ChatStreamEvent>> ContinueApprovalsAsync(ChatSession session,
        IReadOnlyCollection<ChatApprovalDecision> decisions, CancellationToken ct = default)
        => ProcessAsync(session, () => _chatService.ContinueApprovalStreamingAsync(session,
            session.TakeApprovals(decisions), ct), ct);

    /// <summary>Summarizes complete older turns while retaining the original transcript and execution ledger.</summary>
    public async Task<Result<ChatCompactionResult>> CompactAsync(ChatSession session, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ChatCompactionResult>();

        try
        {
            session.BindPartition(await _partitionResolver.ResolveAsync(ct));
            return Result.Success(await _chatService.CompactAsync(session, ct));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Result.Failure<ChatCompactionResult>("Chat operation failed."); }
    }

    /// <summary>Cancels active generation or a paused approval and releases the runtime without executing pending tools.</summary>
    public async Task<Result> CancelAsync(ChatSession session, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            session.BindPartition(await _partitionResolver.ResolveAsync(ct));
            await _chatService.CancelAsync(session);
            return Result.Success();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Result.Failure("Chat operation failed."); }
    }

    /// <summary>Records a failure in the UI consumer against the latest turn.</summary>
    public async Task<Result> RecordErrorAsync(ChatSession session, string error)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat);
        if (!decision.IsAllowed) return decision.ToFailure();

        return Apply(() => session.RecordError(error));
    }

    private async IAsyncEnumerable<Result<ChatStreamEvent>> ProcessAsync(ChatSession session,
        Func<IAsyncEnumerable<ChatStreamEvent>> createStream, [EnumeratorCancellation] CancellationToken ct)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Chat, ct: ct);
        if (!decision.IsAllowed)
        {
            yield return decision.ToFailure<ChatStreamEvent>();
            yield break;
        }

        IAsyncEnumerator<ChatStreamEvent>? enumerator = null;
        string? error = null;
        try
        {
            session.BindPartition(await _partitionResolver.ResolveAsync(ct));
            enumerator = createStream().GetAsyncEnumerator(ct);
        }
        catch (Exception) { error = "Chat execution failed."; }
        if (error is not null) { yield return Result.Failure<ChatStreamEvent>(error); yield break; }

        var principal = await _caller.GetPrincipalAsync(ct);
        var streamEnumerator = enumerator!;
        await using (streamEnumerator)
        {
            while (true)
            {
                bool hasNext = false;
                try
                {
                    using var identity = _principalScope.Use(principal);
                    hasNext = await streamEnumerator.MoveNextAsync();
                }
                catch (OperationCanceledException) { yield break; }
                catch (Exception) { error = "Chat execution failed."; }
                if (error is not null) { yield return Result.Failure<ChatStreamEvent>(error); yield break; }
                if (!hasNext) yield break;
                yield return Result.Success<ChatStreamEvent>(streamEnumerator.Current);
            }
        }
    }

    private static Result Apply(Action action)
    {
        try { action(); return Result.Success(); }
        catch (Exception) { return Result.Failure("Chat operation failed."); }
    }
}
