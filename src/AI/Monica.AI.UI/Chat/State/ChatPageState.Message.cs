using Monica.AI.Chat.Models;
using Monica.AI.UI.Chat.Components;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.AI.UI.Chat.State;

public sealed partial class ChatPageState
{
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
                if (result is { Accepted: true, Value: ChatApprovalChoice choice })
                    runner.Decide(approval, choice);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { SetError(exception.Message); }
            finally { _reviewingApproval = false; }
        }, runner.RequestToken);
    }
}
