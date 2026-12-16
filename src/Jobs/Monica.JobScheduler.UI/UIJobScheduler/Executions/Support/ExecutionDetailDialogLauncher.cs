using Microsoft.Extensions.Localization;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;

/// <summary>
/// Opens execution evidence consistently without changing the caller's current route.
/// </summary>
internal static class ExecutionDetailDialogLauncher
{
    /// <summary>
    /// Reserves an execution-detail dialog session before the inspector renders.
    /// </summary>
    internal static MoDialogSession Open(
        MoDialogs dialogService,
        IStringLocalizer<JobSchedulerResource> localizer,
        string instanceId)
    {
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        return dialogService.Open<ExecutionDetailDialog>(localizer["ExecutionDetail:Title"],
            new Dictionary<string, object?> { [nameof(ExecutionDetailDialog.InstanceId)] = instanceId });
    }

    /// <summary>
    /// Opens one execution-detail dialog and observes it until its business operations retire.
    /// </summary>
    internal static async Task ShowAsync(
        MoDialogs dialogService,
        IStringLocalizer<JobSchedulerResource> localizer,
        string instanceId)
    {
        var dialog = Open(dialogService, localizer, instanceId);
        await dialog.Retirement;
    }
}
