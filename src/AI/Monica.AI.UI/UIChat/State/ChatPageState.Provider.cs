using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.UI.UIChat.Support;
using Monica.AI.UI.UIChat.Components;
using Monica.AI.UI.UIProvider.Components;
using Monica.Core.Results;
using MudBlazor;

namespace Monica.AI.UI.UIChat.State;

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
        DefaultProviderId = selection.ProviderId;
        DefaultModelName = selection.ModelName;
        NotifyStateChanged();
        return true;
    });

    /// <summary>Persists a model-defined reasoning level for the next request.</summary>
    public async Task ChangeReasoningAsync(string? level) => _ = await RunCommandAsync(() => CurrentSession is { } session
        ? SaveSettingsCoreAsync(session, session.Settings with { ReasoningLevel = level }) : Task.FromResult(false));

    /// <summary>Updates automatic compaction for this conversation.</summary>
    public async Task SetAutomaticCompactionAsync(bool enabled) => _ = await RunCommandAsync(() => CurrentSession is { } session
        ? SaveSettingsCoreAsync(session, session.Settings with { AutomaticCompaction = enabled }) : Task.FromResult(false));

    /// <summary>Updates the occupancy threshold and complete recent turns retained during compaction.</summary>
    public async Task SetCompactionPreferencesAsync((double Threshold, int RetainedTurns, int? OutputBudget) preferences) => _ = await RunCommandAsync(() => CurrentSession is { } session
        ? SaveSettingsCoreAsync(session, session.Settings with { CompactionThreshold = preferences.Threshold, RetainedTurns = preferences.RetainedTurns, MaxOutputTokens = preferences.OutputBudget }) : Task.FromResult(false));

    /// <summary>Edits conversation instructions; changes affect the next request.</summary>
    public async Task OpenPromptSettingsAsync() => _ = await RunCommandAsync(async () =>
    {
        if (CurrentSession is not { } session) return false;
        var capturedSettings = session.Settings;
        var capturedRevision = session.PersistenceRevision;
        var parameters = new DialogParameters
        {
            [nameof(ProviderSystemPromptDialog.ProviderName)] = CurrentProviderName,
            [nameof(ProviderSystemPromptDialog.SystemPrompt)] = session.SystemPrompt,
            [nameof(ProviderSystemPromptDialog.IsReadOnly)] = false
        };
        var result = await ShowDialogAsync<ProviderSystemPromptDialog>(
            localizer["Provider:Settings:SystemPrompt"], parameters,
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseButton = true }, _lifetime.Token);
        if (_disposed || CurrentSession != session || session.Settings != capturedSettings || session.PersistenceRevision != capturedRevision || result is not { Canceled: false }) return false;
        return await SaveSettingsCoreAsync(session, capturedSettings with { SystemPrompt = result.Data as string });
    });

    internal async Task<int?> OpenConversationSettingsAsync(int readingWidth, Func<int, Task> previewWidth)
    {
        int? selectedWidth = null;
        await RunCommandAsync(async () =>
        {
            var session = CurrentSession;
            var settings = session?.Settings;
            var revision = session?.PersistenceRevision;
            var result = await ShowDialogAsync<ConversationSettingsDialog>(localizer["Workbench:ConversationSettings"], new()
            {
                [nameof(ConversationSettingsDialog.Settings)] = settings,
                [nameof(ConversationSettingsDialog.Width)] = readingWidth,
                [nameof(ConversationSettingsDialog.ContextUsage)] = session?.ContextUsage,
                [nameof(ConversationSettingsDialog.OnPreviewWidth)] = previewWidth,
                [nameof(ConversationSettingsDialog.OnCompact)] = session is not null && CurrentModel is not null
                    ? (Func<Task<ChatContextUsage?>>)CompactInSettingsAsync : null
            }, new() { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true }, _lifetime.Token);
            if (_disposed || CurrentSession != session || session?.Settings != settings || session?.PersistenceRevision != revision
                || result is not { Canceled: false, Data: ConversationSettingsEdit edit }) return false;
            if (session is not null && edit.Settings is not null && edit.Settings != settings
                && !await SaveSettingsCoreAsync(session, edit.Settings)) return false;
            selectedWidth = edit.ReadingWidth;
            return true;

            async Task<ChatContextUsage?> CompactInSettingsAsync()
            {
                if (session is null || _disposed || IsSending || HasHistoryConflict || HasHistoryLoadFailure
                    || CurrentSession != session || session.Settings != settings || session.PersistenceRevision != revision)
                    return session?.ContextUsage;

                // The settings command already owns the chat operation slot.
                await RunOperationCoreAsync(ct => CompactContextAsync(session, ct));
                revision = session.PersistenceRevision;
                if (!_disposed && ErrorMessage is { } error) snackbar.Add(error, Severity.Error);
                return session.ContextUsage;
            }
        });
        return selectedWidth;
    }

    private async Task<bool> SaveSettingsCoreAsync(ChatSession session, ChatSessionSettings settings)
    {
        if (_disposed || HasHistoryConflict || HasHistoryLoadFailure || CurrentSession != session) return false;
        var result = await chatFacade.UpdateSettingsAsync(session, settings);
        var error = result;
        if (result.IsFailure()) { SetError(error.Message); return false; }
        var saved = await workspace.SaveSessionAsync(session, _lifetime.Token);
        NotifyStateChanged();
        return saved;
    }
}
