using Microsoft.Extensions.Localization;
using Monica.AI.Chat.Models;
using Monica.AI.UI.Localization;
using Monica.UI.Icons;

namespace Monica.AI.UI.Chat.Support;

/// <summary>Formats the same recorded execution facts for transcript, ledger, and inspectors.</summary>
internal static class ChatExecutionPresentation
{
    internal static string Title(ChatExecutionStep step, IStringLocalizer<AIResource> localizer) => step.Kind switch
    {
        ChatExecutionStepKind.ModelRequest => step.Request?.ModelName ?? localizer["Workbench:ModelRequest"],
        ChatExecutionStepKind.Tool => step.Tool?.Name ?? localizer["Workbench:Tool"],
        _ => localizer["Workbench:Compaction"]
    };

    internal static string Status(ChatExecutionStatus status, IStringLocalizer<AIResource> localizer) => status switch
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
        ChatExecutionStepKind.Tool => MoIcons.Wrench,
        ChatExecutionStepKind.Compaction => MoIcons.Minimize,
        _ => MoIcons.Sparkle
    };

    internal static string Duration(TimeSpan? duration) => duration is { } value
        ? value.TotalSeconds < 1 ? $"{value.TotalMilliseconds:0} ms" : $"{value.TotalSeconds:0.00} s"
        : "—";

    internal static string Elapsed(TimeSpan duration, IStringLocalizer<AIResource> l)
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
