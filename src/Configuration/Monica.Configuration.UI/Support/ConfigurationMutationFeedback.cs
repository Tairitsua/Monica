using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using MudBlazor;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationMutationFeedback
{
    public static void Show(ConfigurationMutationGroupApplyResult result, ISnackbar snackbar, IStringLocalizer<ConfigurationUIResource> text)
    {
        if (result.Status == ConfigurationMutationGroupApplyStatus.PartiallyApplied)
            snackbar.Add(text["State:Target:PartialCommit"], Severity.Warning);
        else
            snackbar.Add(text[result.PostCommitIssues.Count == 0 ? "State:Target:Saved" : "State:Target:SavedWithIssues"],
                result.PostCommitIssues.Count == 0 ? Severity.Success : Severity.Warning);
        foreach (var target in result.TargetOutcomes.Where(target => target.Status != ConfigurationMutationOutcomeStatus.Applied))
            snackbar.Add(text["State:Target:TargetFailure", target.TargetSourceKey, target.ErrorMessage ?? result.Message ?? string.Empty], Severity.Warning);
        foreach (var issue in result.PostCommitIssues)
            snackbar.Add(issue.Message, Severity.Warning);
    }
}
