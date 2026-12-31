using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.UI.Chat.Support;
using Monica.AI.UI.Chat.Components;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Chat.State;

public sealed partial class ChatPageState
{
    /// <summary>Atomically selects a provider and model for subsequent requests.</summary>
    public async Task SelectModelAsync((string ProviderId, string ModelName) selection) => _ = await RunCommandAsync(async () =>
    {
        await RefreshProvidersAsync();
        var provider = ChatProviderResolver.FindProvider(Providers, selection.ProviderId);
        if (provider is not { IsValid: true } || !ChatProviderResolver.GetChatModels(provider).Any(model => model.ModelName == selection.ModelName)) return false;
        if (CurrentSession is { } session && !await SaveSettingsCoreAsync(session, session.Settings with { ProviderId = selection.ProviderId, ModelName = selection.ModelName, ReasoningLevel = null })) return false;
        if (_disposed) return false;
        if (CurrentSession is null)
            surface.Draft.Defaults = surface.Draft.Defaults with { ProviderId = selection.ProviderId, ModelName = selection.ModelName };
        NotifyStateChanged();
        return true;
    });

    /// <summary>Persists a model-defined reasoning level for the next request.</summary>
    public async Task ChangeReasoningAsync(string? level) => _ = await RunCommandAsync(() => EditableSettings is { } settings
        ? SaveSettingsCoreAsync(CurrentSession, settings with { ReasoningLevel = level }) : Task.FromResult(false));

    /// <summary>Updates automatic compaction for this conversation.</summary>
    public async Task SetAutomaticCompactionAsync(bool enabled) => _ = await RunCommandAsync(() => CurrentSession is { } session
        ? SaveSettingsCoreAsync(session, session.Settings with { AutomaticCompaction = enabled }) : Task.FromResult(false));

    /// <summary>Updates the occupancy threshold and complete recent turns retained during compaction.</summary>
    public async Task SetCompactionPreferencesAsync((double Threshold, int RetainedTurns, int? OutputBudget) preferences) => _ = await RunCommandAsync(() => CurrentSession is { } session
        ? SaveSettingsCoreAsync(session, session.Settings with { CompactionThreshold = preferences.Threshold, RetainedTurns = preferences.RetainedTurns, MaxOutputTokens = preferences.OutputBudget }) : Task.FromResult(false));

    internal ChatSessionSettings? EditableSettings => CurrentSession?.Settings
        ?? (surface.ExistingDraft?.Defaults is { ProviderId: { } provider } defaults
            ? new ChatSessionSettings(provider, defaults.ModelName, defaults.SystemPrompt)
            : null);

    internal async Task<int?> OpenConversationSettingsAsync(int readingWidth, Func<int, Task> previewWidth)
    {
        int? selectedWidth = null;
        await RunCommandAsync(async () =>
        {
            var session = CurrentSession;
            var settings = EditableSettings;
            var revision = session?.PersistenceRevision;
            var result = await ShowDialogAsync<ConversationSettingsDialog>(localizer["Workbench:ConversationSettings"], new()
            {
                [nameof(ConversationSettingsDialog.Settings)] = settings,
                [nameof(ConversationSettingsDialog.Width)] = readingWidth,
                [nameof(ConversationSettingsDialog.ContextUsage)] = session?.ContextUsage,
                [nameof(ConversationSettingsDialog.OnPreviewWidth)] = previewWidth,
                [nameof(ConversationSettingsDialog.OnCompact)] = session is not null && CurrentModel is not null
                    ? (Func<Task<ChatContextUsage?>>)CompactInSettingsAsync : null
            }, new() { Width = "58rem" }, _lifetime.Token);
            if (_disposed || CurrentSession != session || EditableSettings != settings || session?.PersistenceRevision != revision
                || result is not { Accepted: true, Value: ConversationSettingsEdit edit }) return false;
            if (edit.Settings is not null && edit.Settings != settings
                && !await SaveSettingsCoreAsync(session, edit.Settings)) return false;
            selectedWidth = edit.ReadingWidth;
            return true;

            async Task<ChatContextUsage?> CompactInSettingsAsync()
            {
                if (session is null || _disposed || IsSending || HasHistoryConflict || HasHistoryLoadFailure
                    || CurrentSession != session || session.Settings != settings || session.PersistenceRevision != revision)
                    return session?.ContextUsage;

                // The settings command already owns the chat operation slot.
                await CompactContextAsync();
                revision = session.PersistenceRevision;
                if (!_disposed && ErrorMessage is { } error) notices.Publish(error, MoNoticeKind.Error);
                return session.ContextUsage;
            }
        });
        return selectedWidth;
    }

    private async Task<bool> SaveSettingsCoreAsync(ChatSession? session, ChatSessionSettings settings)
    {
        if (_disposed || HasHistoryConflict || HasHistoryLoadFailure || CurrentSession != session) return false;
        session ??= await surface.MaterializeAsync(_lifetime.Token);
        if (_disposed || session is null) return false;
        var result = await chatFacade.UpdateSettingsAsync(session, settings);
        if (result.IsFailure()) { SetError(result.Message); return false; }
        var saved = await workspace.SaveSessionAsync(session, _lifetime.Token);
        NotifyStateChanged();
        return saved;
    }
}
