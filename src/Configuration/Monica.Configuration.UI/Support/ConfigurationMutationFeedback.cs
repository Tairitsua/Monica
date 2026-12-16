using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationMutationFeedback
{
    public static void Show(ConfigurationMutationGroupApplyResult result, MoNotifications notifications, IStringLocalizer<ConfigurationUIResource> text)
    {
        if (result.Status == ConfigurationMutationGroupApplyStatus.PartiallyApplied)
            notifications.Publish(text["State:Target:PartialCommit"], MoNoticeKind.Warning);
        else
            notifications.Publish(text[result.PostCommitIssues.Count == 0 ? "State:Target:Saved" : "State:Target:SavedWithIssues"],
                result.PostCommitIssues.Count == 0 ? MoNoticeKind.Success : MoNoticeKind.Warning);
        foreach (var target in result.TargetOutcomes.Where(target => target.Status != ConfigurationMutationOutcomeStatus.Applied))
            notifications.Publish(text["State:Target:TargetFailure", target.TargetSourceKey, target.ErrorMessage ?? result.Message ?? string.Empty], MoNoticeKind.Warning);
        foreach (var issue in result.PostCommitIssues)
            notifications.Publish(issue.Message, MoNoticeKind.Warning);
    }
}
