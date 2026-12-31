using Microsoft.AspNetCore.Components.Forms;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.UI.Chat.Components;
using Monica.AI.UI.Chat.Models;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Chat.State;

public sealed partial class ChatPageState
{
    /// <summary>Submits text and staged durable attachments in their selected order.</summary>
    public Task SendMessageAsync(ChatSendRequest request)
    {
        if (IsHistoryBusy || IsInputBlocked) return Task.CompletedTask;
        var attachments = _attachments;
        if (attachments.Any(item => item.Kind == ChatAttachmentKind.Image) && CurrentModel?.SupportsImage != true)
        {
            SetError(localizer["Workbench:ImageUnsupported"]);
            return Task.CompletedTask;
        }
        if (attachments.Any(item => item.Kind == ChatAttachmentKind.Document && !item.HasExtractedText) && CurrentModel?.SupportsDocuments != true)
        {
            SetError(localizer["Workbench:DocumentUnsupported"]);
            return Task.CompletedTask;
        }
        return runner.SendAsync(request.Message, SessionDefaults, attachments, () =>
        {
            request.Accepted = true;
            attachments.Clear();
        }, _options.RequestTimeoutMs);
    }

    /// <summary>Edits a user turn and regenerates from that point.</summary>
    public Task EditMessageAsync((AIChatMessage Message, string NewContent) edit)
        => IsHistoryBusy || IsInputBlocked ? Task.CompletedTask
            : runner.EditAsync(edit.Message.Id, edit.NewContent, _options.RequestTimeoutMs);

    /// <summary>Regenerates the selected assistant turn using current settings.</summary>
    public Task RetryMessageAsync(AIChatMessage message)
        => IsHistoryBusy || IsInputBlocked ? Task.CompletedTask
            : runner.RetryAsync(message.Id, _options.RequestTimeoutMs);

    /// <summary>Compacts context while preserving the transcript and execution records.</summary>
    public Task CompactAsync() => IsHistoryBusy || IsInputBlocked ? Task.CompletedTask : CompactContextAsync();

    private async Task CompactContextAsync()
    {
        var compacted = await runner.CompactAsync(_options.RequestTimeoutMs);
        if (!_disposed && compacted is not null) notices.Publish(compacted.Applied
            ? localizer["Workbench:CompactionSummary", compacted.BeforeTokens, compacted.AfterTokens]
            : compacted.Reason ?? localizer["Workbench:NothingToCompact"], MoNoticeKind.Info);
    }

    /// <summary>Requests cancellation. Interrupted work remains inspectable.</summary>
    public Task CancelAsync() => runner.CancelAsync();

    private bool _reviewingApproval;

    internal void DecideApproval(ChatApprovalRequestEvent approval, bool approved) =>
        runner.Decide(approval, approved);

    internal Task ReviewApprovalAsync(ChatApprovalRequestEvent approval)
    {
        if (_disposed || _reviewingApproval || !ReferenceEquals(PendingApproval, approval)
            || !runner.IsRunning) return Task.CompletedTask;

        _reviewingApproval = true;
        return _operations.RunAsync(async token =>
        {
            try
            {
                var result = await ShowDialogAsync<ChatApprovalDialog>(localizer[approval.SkillScript is null ? "Chat:Approval:ToolTitle" : "Chat:Approval:Title"],
                    new Dictionary<string, object?> { [nameof(ChatApprovalDialog.Request)] = approval },
                    new MoDialogOptions { Width = "58rem" }, token);
                if (result is { Accepted: true, Value: bool approved })
                    DecideApproval(approval, approved);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { SetError(exception.Message); }
            finally { _reviewingApproval = false; }
        }, runner.RequestToken);
    }

    /// <summary>Persists selected files before accepting them into a request.</summary>
    public Task UploadAttachmentsAsync(InputFileChangeEventArgs args)
    {
        if (IsHistoryBusy || _disposed || HasHistoryConflict || HasHistoryLoadFailure) return Task.CompletedTask;
        IsUploading = true;
        return _operations.RunAsync(_ => UploadAttachmentsCoreAsync(args));
    }

    private async Task UploadAttachmentsCoreAsync(InputFileChangeEventArgs args)
    {
        IsUploading = true;
        NotifyStateChanged();
        try
        {
            var session = CurrentSession ?? await TryCreateSessionAsync();
            if (session is null) return;
            foreach (var file in args.GetMultipleFiles(10))
            {
                await using var data = file.OpenReadStream(aiOptions.Value.MaxChatAttachmentBytes, _lifetime.Token);
                var result = await attachmentFacade.UploadAsync(session.SessionId, file.Name, file.ContentType, data, _lifetime.Token);
                var error = result.WithoutData();
                var attachment = result.Data;
                if (result.IsFailure() || attachment is null) { SetError(error.Message); continue; }
                if (_disposed) return;
                _attachments.Add(attachment);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { SetError(exception.Message); }
        finally { IsUploading = false; NotifyStateChanged(); }
    }

    /// <summary>Removes an attachment that has not yet been submitted.</summary>
    public async Task RemoveAttachmentAsync(ChatAttachmentReference attachment) => _ = await RunCommandAsync(() => RemoveAttachmentCoreAsync(attachment));

    private async Task<bool> RemoveAttachmentCoreAsync(ChatAttachmentReference attachment)
    {
        if (_disposed || !_attachments.Contains(attachment) || CurrentSessionId is not { } id) return false;
        var result = await attachmentFacade.DeleteAsync(id, attachment.Id, _lifetime.Token);
        var error = result;
        if (result.IsFailure()) { SetError(error.Message); return false; }
        if (_disposed || CurrentSessionId != id) return false;
        _attachments.Remove(attachment);
        NotifyStateChanged();
        return true;
    }
    private async Task<bool> DiscardAttachmentsAsync()
    {
        foreach (var attachment in _attachments.ToArray())
            if (!await RemoveAttachmentCoreAsync(attachment)) return false;
        return true;
    }
}
