using Microsoft.AspNetCore.Components.Forms;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.UI.Chat.Components;
using Monica.AI.UI.Chat.Models;
using Monica.AI.UI.Chat.Support;
using Monica.Core.Results;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Chat.State;

public sealed partial class ChatPageState
{
    /// <summary>Submits text and staged durable attachments in their selected order.</summary>
    public Task SendMessageAsync(ChatSendRequest request)
        => RunOperationAsync(async ct =>
        {
            if (string.IsNullOrWhiteSpace(request.Message) && _attachments.Count == 0) return;
            var session = CurrentSession ?? await TryCreateSessionAsync();
            if (session is null) return;
            ct.ThrowIfCancellationRequested();
            if (_attachments.Any(item => item.Kind == ChatAttachmentKind.Image) && CurrentModel?.SupportsImage != true)
            {
                SetError(localizer["Workbench:ImageUnsupported"]);
                return;
            }
            if (_attachments.Any(item => item.Kind == ChatAttachmentKind.Document && !item.HasExtractedText) && CurrentModel?.SupportsDocuments != true)
            {
                SetError(localizer["Workbench:DocumentUnsupported"]);
                return;
            }
            if (session.Messages.Count == 0)
                _ = await chatFacade.RenameAsync(session, ChatProviderResolver.GenerateSessionTitle(
                    string.IsNullOrWhiteSpace(request.Message) ? _attachments[0].FileName : request.Message));
            var parts = new List<ChatContentPart>();
            if (!string.IsNullOrWhiteSpace(request.Message)) parts.Add(ChatContentPart.FromText(request.Message.Trim()));
            parts.AddRange(_attachments.Select(ChatContentPart.FromAttachment));
            request.Accepted = true;
            _attachments.Clear();
            await runner.StartStreamAsync(session, chatFacade.SendMessageStreamingAsync(session, new ChatUserInput { Parts = parts }, ct), ct);
        });

    /// <summary>Edits a user turn and regenerates from that point.</summary>
    public Task EditMessageAsync((AIChatMessage Message, string NewContent) edit)
        => RunOperationAsync(async ct =>
        {
            if (CurrentSession is { } session)
                await runner.StartStreamAsync(session, chatFacade.EditMessageAsync(session, edit.Message.Id, edit.NewContent, ct), ct);
        });

    /// <summary>Regenerates the selected assistant turn using current settings.</summary>
    public Task RetryMessageAsync(AIChatMessage message)
        => RunOperationAsync(async ct =>
        {
            if (CurrentSession is { } session)
                await runner.StartStreamAsync(session, chatFacade.RetryMessageAsync(session, message.Id, ct), ct);
        });

    /// <summary>Compacts context while preserving the transcript and execution records.</summary>
    public Task CompactAsync() => RunOperationAsync(ct => CurrentSession is { } session
        ? CompactContextAsync(session, ct) : Task.CompletedTask);

    private async Task CompactContextAsync(ChatSession session, CancellationToken ct)
    {
        var result = await chatFacade.CompactAsync(session, ct);
        var error = result.WithoutData();
        var compacted = result.Data;
        if (result.IsFailure() || compacted is null) SetError(error.Message);
        else if (!_disposed) notices.Publish(compacted.Applied
            ? localizer["Workbench:CompactionSummary", compacted.BeforeTokens, compacted.AfterTokens]
            : compacted.Reason ?? localizer["Workbench:NothingToCompact"], MoNoticeKind.Info);
    }

    /// <summary>Requests cancellation; the recorded interrupted work remains inspectable.</summary>
    public Task CancelAsync() => runner.CancelAsync();

    private Task RunOperationAsync(Func<CancellationToken, Task> operation) =>
        IsHistoryBusy || _disposed || HasHistoryConflict || HasHistoryLoadFailure
            ? Task.CompletedTask : RunOperationCoreAsync(operation);

    private Task RunOperationCoreAsync(Func<CancellationToken, Task> operation) =>
        runner.RunAsync(operation, _options.RequestTimeoutMs);

    private bool _reviewingExternalApproval;

    internal void DecideExternalApproval(ChatApprovalRequestEvent approval, bool approved) =>
        runner.Decide(approval, approved);

    internal Task ReviewExternalApprovalAsync(ChatApprovalRequestEvent approval)
    {
        if (_disposed || _reviewingExternalApproval || !ReferenceEquals(PendingExternalApproval, approval)
            || !runner.IsRunning) return Task.CompletedTask;

        _reviewingExternalApproval = true;
        var token = runner.RequestToken;
        return _operations.RunAsync(async _ =>
        {
            try
            {
                var result = await ShowDialogAsync<ExternalScriptApprovalDialog>(localizer[approval.Source == "Tool" ? "Chat:Approval:ToolTitle" : "Chat:Approval:Title"],
                    new Dictionary<string, object?> { [nameof(ExternalScriptApprovalDialog.Request)] = approval },
                    new MoDialogOptions { Width = "58rem" }, token);
                if (result is { Accepted: true, Value: bool approved })
                    DecideExternalApproval(approval, approved);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { SetError(exception.Message); }
            finally { _reviewingExternalApproval = false; }
        });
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
