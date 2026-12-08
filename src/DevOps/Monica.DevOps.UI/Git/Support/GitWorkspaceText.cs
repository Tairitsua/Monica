using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Support;
using Monica.DevOps.UI.Localization;

namespace Monica.DevOps.UI.Git.Support;

/// <summary>Formats the workbench's localized labels and redacted Git evidence.</summary>
public sealed class GitWorkspaceText(IStringLocalizer<GitResource> localizer, GitPresentationPrivacy privacy)
{
    internal string T(string key, params object[] args) =>
        (args.Length == 0 ? localizer[key] : localizer[key, args]).Value;

    internal static string KeyPart(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    internal string Safe(string? value) => privacy.Redact(value);
    internal string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : Safe(value);
    internal string Status(GitRepositorySyncState state) => T($"GitWorkbench:States:{state}");
    internal string Stage(string? stage) => string.IsNullOrWhiteSpace(stage)
        ? "—"
        : localizer[$"GitWorkbench:Stages:{stage}"] is { ResourceNotFound: false } label ? label : Safe(stage);
    internal string Outcome(GitHistoryOutcome outcome) => T($"GitWorkbench:Outcomes:{outcome}");
    internal string Trigger(GitSyncTrigger? trigger) => trigger is { } sync
        ? T($"GitWorkbench:Triggers:{sync}")
        : T("GitWorkbench:Triggers:DeleteLocal");
    internal string Auth(GitAuthenticationType auth) => T($"GitWorkbench:AuthTypes:{auth}");
    internal string Boolean(bool value) => T(value ? "GitWorkbench:Yes" : "GitWorkbench:No");
    internal string Duration(double? milliseconds)
    {
        if (milliseconds is not { } value) return "—";
        return value < 1000 ? T("GitWorkbench:DurationMs", value.ToString("0", CultureInfo.CurrentCulture))
            : T("GitWorkbench:DurationSeconds", (value / 1000).ToString("0.0", CultureInfo.CurrentCulture));
    }

    internal string EventMessage(GitSyncHistoryEntry entry) => entry.Outcome switch
    {
        GitHistoryOutcome.Updated => T("GitWorkbench:ResultUpdated", Trigger(entry.Trigger)),
        GitHistoryOutcome.UpToDate => T("GitWorkbench:ResultUnchanged", Trigger(entry.Trigger)),
        GitHistoryOutcome.Syncing => T(entry.Operation == GitHistoryOperation.Sync ? "GitWorkbench:ResultPending" : "GitWorkbench:ResultDeleting"),
        GitHistoryOutcome.Deleted => T(entry.LocalPathExisted == false ? "GitWorkbench:ResultAlreadyAbsent" : "GitWorkbench:ResultDeleted"),
        _ => Display(entry.Message)
    };

    internal static string ShortCommit(string? commit) =>
        string.IsNullOrWhiteSpace(commit) ? "—" : commit[..Math.Min(7, commit.Length)];

    internal static string Bytes(long bytes, bool showExact = false) =>
        GitWorkspacePresentation.FormatBytes(bytes, showExact, "0.0");
}
