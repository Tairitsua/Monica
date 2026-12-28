using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationMutationFeedback
{
    public static void Show(ConfigurationMutationGroupApplyResult result, MoNotifications notifications, IStringLocalizer<ConfigurationUIResource> text)
    {
        notifications.Publish(text[result.PostCommitIssues.Count == 0 ? "State:Target:Saved" : "State:Target:SavedWithIssues"],
                result.PostCommitIssues.Count == 0 ? MoNoticeKind.Success : MoNoticeKind.Warning);
        foreach (var issue in result.PostCommitIssues)
            notifications.Publish(issue.Message, MoNoticeKind.Warning);
    }
}
