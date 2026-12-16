using System.Text.Json;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;

/// <summary>
/// Formats execution evidence consistently across the ledger and detail dialog.
/// </summary>
internal static class ExecutionUiPresentation
{
    private static readonly JsonSerializerOptions INDENTED_JSON_OPTIONS = new()
    {
        WriteIndented = true
    };

    internal static string ExportDiagnostics(JobExecutionSummary execution, DateTimeOffset observedAtUtc)
    {
        return JsonSerializer.Serialize(
            new { ObservedAtUtc = observedAtUtc, Execution = execution },
            INDENTED_JSON_OPTIONS);
    }

    internal static (string Message, MoNoticeKind Kind) GetCancellationFeedback(
        ExecutionCancellationUiResult result,
        IStringLocalizer<JobSchedulerResource> localizer)
    {
        if (result.Error is not null)
        {
            return (result.Error, MoNoticeKind.Error);
        }

        if (!result.IsAuthorized)
        {
            return (localizer["Access:ActionDenied"].Value, MoNoticeKind.Error);
        }

        return result.Status switch
        {
            JobCancellationStatus.Cancelled => (localizer["Executions:Cancel:Cancelled"].Value, MoNoticeKind.Success),
            JobCancellationStatus.CancellationRequested => (localizer["Executions:Cancel:Requested"].Value, MoNoticeKind.Success),
            JobCancellationStatus.AlreadyTerminal => (localizer["Executions:Cancel:AlreadyTerminal"].Value, MoNoticeKind.Info),
            JobCancellationStatus.NotFound => (localizer["Executions:Cancel:NotFound"].Value, MoNoticeKind.Warning),
            _ => (localizer["Executions:Cancel:Failed"].Value, MoNoticeKind.Error)
        };
    }

    internal static string GetStateIcon(JobExecutionState state) => state switch
    {
        JobExecutionState.Queued => MoIcons.Clock,
        JobExecutionState.Running => MoIcons.PlayCircle,
        JobExecutionState.Succeeded => MoIcons.Success,
        JobExecutionState.Failed => MoIcons.Error,
        JobExecutionState.Cancelled => MoIcons.Error,
        JobExecutionState.Skipped => MoIcons.SkipNext,
        _ => MoIcons.Circle
    };
}
