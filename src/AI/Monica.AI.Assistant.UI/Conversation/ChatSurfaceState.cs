using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.AI.Assistant.UI.Localization;
using Monica.AI.Chat.Abstractions;
using Monica.AI.Chat.Facades;
using Monica.AI.Chat.Models;
using Monica.AI.Chat.Services;
using Monica.AI.Facades;
using Monica.AI.Models;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.Core.Results;
using Monica.Modules;

namespace Monica.AI.Assistant.UI.Conversation;

/// <summary>Circuit-owned editor state for all conversation views. The runner owns execution.</summary>
public sealed class ChatSurfaceState(
    ChatSessionWorkspace workspace, ChatConversationRunner runner, ChatFacade chat,
    AgentCapabilityFacade capabilities, ChatAttachmentFacade attachments,
    IChatHistoryPartitionResolver partitions, AuthenticationStateProvider authentication,
    NavigationManager navigation, IOptions<ModuleAIOption> options,
    IStringLocalizer<AssistantResource> localizer, IChatAttachmentStore attachmentStore,
    ILogger<ChatSurfaceState> logger) : IAsyncDisposable
{
    private readonly ConversationDraftStore _drafts = new();
    private ChatHistoryPartition? _partition;
    private SynchronizationContext? _dispatcher;
    private ChatSessionDefaults _entry = new();
    private bool _followPage;
    private ConversationDraft? _binding;
    private Task? _initialization;
    private bool _retired;

    internal event Action? Changed;
    internal bool IsUploading { get; private set; }
    internal bool Preparing { get; private set; }
    internal bool Blocked => _retired || !workspace.IsInitialized || workspace.HasLoadFailure || workspace.IsConflicted;
    internal bool Busy => Blocked || runner.IsRunning || IsUploading || Preparing;
    internal ConversationDraft Draft
    {
        get
        {
            BindCreatedSession();
            return _drafts.Get(workspace.CurrentSession, _entry, _followPage);
        }
    }
    internal ConversationDraft? ExistingDraft => _drafts.Find(workspace.CurrentSession);
    internal ChatAccessMode MaximumAccess => options.Value.MaximumChatAccess;
    internal ChatAccessMode AccessMode => workspace.CurrentSession?.AccessMode ?? Draft.Defaults.AccessMode
        ?? (MaximumAccess == ChatAccessMode.ReadOnly ? ChatAccessMode.ReadOnly : ChatAccessMode.Default);
    internal IReadOnlyList<ChatToolGrant> ToolGrants => workspace.CurrentSession?.ToolGrants ?? [];

    internal void SetAccessMode(ChatAccessMode mode)
    {
        if (Busy || mode > MaximumAccess) return;
        if (workspace.CurrentSession is { } session) session.SetAccessMode(mode);
        else Draft.Defaults = Draft.Defaults with { AccessMode = mode };
        Changed?.Invoke();
    }

    internal void Revoke(ChatToolGrant? grant)
    {
        if (Busy) return;
        workspace.CurrentSession?.RevokeToolGrant(grant);
        Changed?.Invoke();
    }

    internal IReadOnlyList<AgentCapabilityReferenceCandidate> Candidates { get; private set; } = [];
    internal IReadOnlyList<AIProviderInfo> Providers { get; private set; } = [];
    internal string? ProviderId => workspace.CurrentSession?.ProviderId ?? Draft.Defaults.ProviderId;
    internal string? ModelName => workspace.CurrentSession?.ModelName ?? Draft.Defaults.ModelName;
    internal LLMModelInfo? Model => ChatProviderResolver.ResolveLLMModel(
        ChatProviderResolver.GetChatModels(ChatProviderResolver.FindProvider(Providers, ProviderId)), ModelName);

    internal async Task InitializeAsync(ChatSessionDefaults defaults, bool followPage, CancellationToken ct)
    {
        // Set the initiating defaults before the first await. An intervening render must not claim the draft.
        _entry = defaults;
        _followPage = followPage;
        await (_initialization ??= InitializeWorkspaceAsync()).WaitAsync(ct);
        if (_retired) return;
        await RefreshProvidersAsync();
        ct.ThrowIfCancellationRequested();
        if (workspace.CurrentSession is null) Draft.Defaults = Resolve(Draft.Defaults);
        else _ = Draft;
        await RefreshCandidatesAsync(ct);
    }

    private async Task InitializeWorkspaceAsync()
    {
        _dispatcher = SynchronizationContext.Current;
        _partition = await partitions.ResolveAsync();
        authentication.AuthenticationStateChanged += AuthenticationChanged;
        workspace.StateChanged += WorkspaceChanged;
        await workspace.InitializeAsync();
    }

    internal async Task RefreshProvidersAsync()
    {
        Providers = ChatProviderResolver.GetChatProviders((await chat.GetProvidersAsync()).Data ?? []);
        _defaultId = (await chat.GetDefaultProviderAsync()).Data?.ProviderId;
        _entry = Resolve(_entry);
    }

    private string? _defaultId;
    private ChatSessionDefaults Resolve(ChatSessionDefaults defaults)
    {
        var provider = defaults.ProviderId is null ? ChatProviderResolver.GetPreferredChatProvider(Providers, _defaultId)
            : ChatProviderResolver.FindProvider(Providers, defaults.ProviderId);
        return defaults with
        {
            ProviderId = defaults.ProviderId ?? provider?.ProviderId,
            ModelName = defaults.ModelName ?? ChatProviderResolver.GetPreferredChatModel(provider)
        };
    }

    internal async Task RefreshCandidatesAsync(CancellationToken ct)
    {
        var result = await capabilities.GetReferenceCandidatesAsync(ct);
        ct.ThrowIfCancellationRequested();
        Candidates = result.Data ?? [];
        if (result.IsFailure()) runner.Error = result.Message;
    }

    internal async Task<ChatSession?> NewAsync(ChatSessionDefaults defaults, bool followPage, CancellationToken ct)
    {
        if (Busy) return null;
        return await CreateAsync(workspace.CurrentSession is null ? Draft : new(Resolve(defaults), followPage), ct);
    }

    // Uploads and explicit settings changes need a saved owner. Merely changing views does not.
    internal Task<ChatSession?> MaterializeAsync(CancellationToken ct) =>
        workspace.CurrentSession is { } session ? Task.FromResult<ChatSession?>(session) : CreateAsync(Draft, ct);

    private async Task<ChatSession?> CreateAsync(ConversationDraft draft, CancellationToken ct)
    {
        _binding = draft;
        try { return await runner.CreateSessionAsync(draft.Defaults, ct); }
        finally { _binding = null; }
    }

    internal async Task SendAsync(int timeoutMs)
    {
        if (Busy || Model is null) return;
        var draft = Draft;
        var submitted = draft.Attachments.ToArray();
        var revision = draft.Revision;
        if (submitted.Any(a => a.Kind == ChatAttachmentKind.Image && Model.SupportsImage != true))
        {
            Report("Workbench:ImageUnsupported");
            return;
        }
        if (submitted.Any(a => a.Kind == ChatAttachmentKind.Document && !a.HasExtractedText && Model.SupportsDocuments != true))
        {
            Report("Workbench:DocumentUnsupported");
            return;
        }

        Preparing = true;
        if (workspace.CurrentSession is null) _binding = draft;
        try
        {
            await runner.SendAsync(draft.Text, draft.Defaults, submitted, () =>
            {
                draft.Accept(revision, submitted, runner.ActiveSession!.PersistenceRevision);
                Preparing = false;
                Changed?.Invoke();
            }, timeoutMs);
        }
        finally
        {
            _binding = null;
            Preparing = false;
            Changed?.Invoke();
        }
    }

    internal async Task UploadAsync(InputFileChangeEventArgs files, CancellationToken ct)
    {
        if (Busy) return;
        IsUploading = true;
        var draft = Draft;
        Changed?.Invoke();
        try
        {
            var session = await MaterializeAsync(ct);
            if (session is null) return;
            foreach (var file in files.GetMultipleFiles(10))
            {
                await using var data = file.OpenReadStream(options.Value.MaxChatAttachmentBytes, ct);
                var result = await attachments.UploadAsync(session.SessionId, file.Name, file.ContentType, data, ct);
                if (result.IsFailure() || result.Data is not { } attachment)
                {
                    runner.Error = result.WithoutData().Message;
                    continue;
                }
                if (ReferenceEquals(_drafts.Find(session), draft)) draft.Attachments.Add(attachment);
                else await ReleaseAsync([(session.SessionId, attachment)]);
                Changed?.Invoke();
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { Report("Assistant:UploadInterrupted"); }
        catch (Exception ex) { runner.Error = ex.Message; }
        finally
        {
            IsUploading = false;
            Changed?.Invoke();
        }
    }

    internal async Task RemoveAsync(ChatAttachmentReference item, CancellationToken ct)
    {
        if (Busy || workspace.CurrentSessionId is not { } id || !Draft.Attachments.Contains(item)) return;
        var draft = Draft;
        IsUploading = true;
        Changed?.Invoke();
        try
        {
            var result = await attachments.DeleteAsync(id, item.Id, ct);
            if (result.IsFailure()) runner.Error = result.Message;
            else draft.Attachments.Remove(item);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { IsUploading = false; Changed?.Invoke(); }
    }

    private void Report(string key)
    {
        runner.Error = localizer[key];
        Changed?.Invoke();
    }

    private void BindCreatedSession()
    {
        if (_binding is { } draft && workspace.CurrentSession is { } session && _drafts.Find(session) is null)
        {
            _drafts.Bind(session, draft);
            _binding = null;
        }
    }

    private void WorkspaceChanged()
    {
        BindCreatedSession();
        // Archive, deletion, pruning and successful reload all retire the loaded instance.
        var removed = _drafts.Retire(workspace.GetLoadedSession).ToArray();
        if (removed.Length > 0) _ = ReleaseAsync(removed);
    }

    private async Task ReleaseAsync((string SessionId, ChatAttachmentReference Attachment)[] removed)
    {
        // Only reclaim references returned by this circuit's own uploads. The caller may already
        // have changed or disconnected. Stores must retain anything a saved transcript owns.
        if (_partition is not { } owner) return;
        foreach (var (id, item) in removed)
        {
            try { await attachmentStore.DeleteAsync(owner, id, item.Id); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not discard an uncommitted chat attachment."); }
        }
    }

    private void AuthenticationChanged(Task<AuthenticationState> state) =>
        _dispatcher?.Post(ignored => _ = RefreshIdentityAsync(state), null);

    private async Task RefreshIdentityAsync(Task<AuthenticationState> state)
    {
        if (_retired) return;
        try
        {
            await state;
            if (_partition == await partitions.ResolveAsync()) return;
        }
        catch (Exception ex) { logger.LogWarning(ex, "Cannot verify the current conversation identity."); }
        if (_retired) return;
        _retired = true;
        await runner.CancelAsync();
        var removed = RetireDrafts();
        navigation.Refresh(forceReload: true);
        await ReleaseAsync(removed);
    }

    private (string SessionId, ChatAttachmentReference Attachment)[] RetireDrafts()
    {
        var removed = _drafts.Retire(_ => null).ToArray();
        _drafts.Clear();
        return removed;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _retired = true;
        authentication.AuthenticationStateChanged -= AuthenticationChanged;
        workspace.StateChanged -= WorkspaceChanged;
        await ReleaseAsync(RetireDrafts());
    }
}
