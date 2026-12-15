using Microsoft.Extensions.Localization;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.Modules;

namespace Monica.JobScheduler.UI.UIJobScheduler.Shared;

internal static class SchedulerPresentation
{
    internal static JobAuthorizationResource Resource(this JobDefinition definition) =>
        new(definition.SchedulerScopeKey, definition.OwnerKey, definition.Declaration.JobKey);

    internal static JobAuthorizationResource Resource(this JobExecutionSummary execution) =>
        new(execution.Template.SchedulerScopeKey, execution.Template.OwnerKey, execution.Template.JobKey);

    internal static bool AccessDenied(this IResultEnvelope result) =>
        result.Status is ResultStatus.Unauthorized or ResultStatus.Forbidden;

    internal static string? DisplayMessage(this IResultEnvelope result, IStringLocalizer<JobSchedulerResource> localizer) =>
        result.AccessDenied() ? localizer["Access:ActionDenied"].Value : result.Message;
}
