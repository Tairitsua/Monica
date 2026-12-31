using Monica.AI.Models;
using Monica.AI.UI.Shared.Components;

namespace Monica.AI.UI.Chat.State;

public sealed partial class ChatPageState
{
    /// <summary>Creates and selects a durable conversation.</summary>
    public async Task CreateNewSessionAsync() => _ = await RunHistoryOperationAsync(async () =>
    {
        await RefreshProvidersAsync();
        var defaults = new ChatSessionDefaults(SystemPrompt: _options.DefaultSystemPrompt);
        if (_disposed || Providers.Count == 0 || await surface.NewAsync(defaults, followPage: false, _lifetime.Token) is null) return false;
        InspectedStep = null;
        return true;
    });

    /// <summary>Selects a conversation within the current identity partition.</summary>
    public async Task SelectSessionAsync(string id) => _ = await RunHistoryOperationAsync(async () =>
    {
        if (await workspace.SelectSessionAsync(id, _lifetime.Token) is null) return false;
        InspectedStep = null;
        ErrorMessage = null;
        return true;
    });

    /// <summary>Toggles a conversation pin without altering its transcript.</summary>
    public async Task TogglePinAsync(string id) => _ = await RunHistoryOperationAsync(async () =>
    {
        var summary = Sessions.FirstOrDefault(item => item.SessionId == id);
        return summary is not null && await workspace.SetPinnedAsync(id, !summary.IsPinned, _lifetime.Token);
    });

    /// <summary>Archives a conversation while retaining its transcript and attachments.</summary>
    public async Task ArchiveSessionAsync(string id) => _ = await RunHistoryOperationAsync(async () =>
    {
        if (!await workspace.SetArchivedAsync([id], true, _lifetime.Token)) return false;
        InspectedStep = null;
        return true;
    });

    /// <summary>Restores selected archived conversations without changing the current selection.</summary>
    public Task<bool> RestoreArchivedSessionsAsync(IReadOnlyList<string> ids)
        => RunHistoryOperationAsync(() => workspace.SetArchivedAsync(ids, false, _lifetime.Token));

    /// <summary>Permanently removes the selection after the archive manager obtains explicit confirmation.</summary>
    public Task<bool> DeleteArchivedSessionsAsync(IReadOnlyList<string> ids)
        => RunHistoryOperationAsync(() => workspace.DeleteArchivedSessionsAsync(ids, _lifetime.Token));

    /// <summary>Explicitly discards conflicting in-memory edits and reloads durable history.</summary>
    public async Task ReloadHistoryAsync() => _ = await RunCommandAsync(async () =>
    {
        var confirmed = await ShowDialogAsync<AIAdministrationConfirmation>(localizer["Workbench:ReloadHistory"], new()
        {
            [nameof(AIAdministrationConfirmation.Title)] = localizer["Workbench:ReloadHistory"].Value,
            [nameof(AIAdministrationConfirmation.Description)] = localizer["Workbench:ReloadHistoryConfirm"].Value,
            [nameof(AIAdministrationConfirmation.ConfirmText)] = localizer["Workbench:ReloadHistory"].Value
        }, new() { Width = "36rem" }, _lifetime.Token);
        if (_disposed || confirmed is not { Accepted: true, Value: true }) return false;
        await workspace.ReloadAsync(_lifetime.Token);
        InspectedStep = null;
        return true;
    }, allowConflict: true);

    private Task<bool> RunHistoryOperationAsync(Func<Task<bool>> action, bool allowConflict = false)
    {
        if (_disposed || IsHistoryBusy || (HasHistoryConflict || HasHistoryLoadFailure) && !allowConflict) return Task.FromResult(false);
        IsHistoryUpdating = true;
        return _operations.RunAsync(_ => RunHistoryOperationCoreAsync(action));
    }

    private async Task<bool> RunHistoryOperationCoreAsync(Func<Task<bool>> action)
    {
        IsHistoryUpdating = true;
        NotifyStateChanged();
        try { return await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (Exception exception) { SetError(exception.Message); return false; }
        finally { IsHistoryUpdating = false; NotifyStateChanged(); }
    }
}
