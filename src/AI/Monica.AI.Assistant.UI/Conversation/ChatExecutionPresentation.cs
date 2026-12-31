using Microsoft.Extensions.Localization;
using Monica.AI.Assistant.UI.Localization;
using Monica.AI.Chat.Models;

namespace Monica.AI.Assistant.UI.Conversation;

/// <summary>Formats the same recorded execution facts for transcript, ledger, and inspectors.</summary>
internal static class ChatExecutionPresentation
{
    internal static string Title(ChatExecutionStep step, IStringLocalizer<AssistantResource> localizer) => step.Kind switch
    {
        ChatExecutionStepKind.ModelRequest => step.Request?.ModelName ?? localizer["Workbench:ModelRequest"],
        ChatExecutionStepKind.Tool => step.Tool?.Name ?? localizer["Workbench:Tool"],
        _ => localizer["Workbench:Compaction"]
    };

    internal static string Approval(ChatApprovalSource approval, IStringLocalizer<AssistantResource> localizer) => approval switch
    {
        ChatApprovalSource.Once => localizer["Access:Once"],
        ChatApprovalSource.Granted => localizer["Access:Granted"],
        ChatApprovalSource.Session => localizer["Access:Session"],
        _ => localizer["Access:Full"]
    };

    internal static string Status(ChatExecutionStatus status, IStringLocalizer<AssistantResource> localizer) => status switch
    {
        ChatExecutionStatus.Running => localizer["Workbench:Status:Running"],
        ChatExecutionStatus.Completed => localizer["Workbench:Status:Completed"],
        ChatExecutionStatus.Failed => localizer["Workbench:Status:Failed"],
        ChatExecutionStatus.Cancelled => localizer["Workbench:Status:Cancelled"],
        ChatExecutionStatus.AwaitingApproval => localizer["Workbench:Status:AwaitingApproval"],
        _ => localizer["Workbench:Status:Interrupted"]
    };

    internal static string StatusTone(ChatExecutionStatus status) => status switch
    {
        ChatExecutionStatus.Completed => "success",
        ChatExecutionStatus.Failed => "error",
        ChatExecutionStatus.Cancelled or ChatExecutionStatus.Interrupted => "warning",
        _ => "info"
    };

    internal static string StatusIconStyle(ChatExecutionStatus status) => $"color:var(--mo-color-{StatusTone(status)})";

    internal static string Icon(ChatExecutionStepKind kind) => kind switch
    {
        ChatExecutionStepKind.Tool => ChatIcons.Wrench,
        ChatExecutionStepKind.Compaction => ChatIcons.Minimize,
        _ => ChatIcons.Sparkle
    };

    internal static string Duration(TimeSpan? duration) => duration is { } value
        ? value.TotalSeconds < 1 ? $"{value.TotalMilliseconds:0} ms" : $"{value.TotalSeconds:0.00} s"
        : "—";

    internal static string Elapsed(TimeSpan duration, IStringLocalizer<AssistantResource> l)
    {
        var seconds = (int)Math.Round(duration.TotalSeconds);
        return duration.TotalSeconds switch
        {
            < 1 => Duration(duration),
            < 60 => l["Activity:Seconds", duration.TotalSeconds],
            _ => l["Activity:Minutes", seconds / 60, seconds % 60]
        };
    }

    internal static string Tokens(int? count) => count is { } value ? $"{value:N0}" : "—";

    internal static string SearchText(ChatExecutionStep step) => string.Join(' ',
        step.Request?.ModelName, step.Request?.ProviderId, step.Tool?.Name,
        step.Tool?.Arguments, step.Tool?.Result, step.Error,
        string.Join(' ', step.Request?.Output.Select(part => part.Text) ?? []),
        step.Compaction?.Summary);
}
