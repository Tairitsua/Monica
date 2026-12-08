using Microsoft.Extensions.Localization;
using Monica.DevOps.UI.Localization;
using Monica.DevOps.Terminal.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.DevOps.UI.Terminal.State;

internal static class TerminalPresentation
{
    internal static readonly TimeSpan ProgressDelay = TimeSpan.FromMilliseconds(180);

    internal static TerminalActiveCommandSnapshot? VisibleCommand(TerminalSessionSnapshot? session, DateTimeOffset? observedAt) =>
        session?.ActiveCommand is { } command &&
        (command.CancellationRequested || observedAt - command.StartedAt >= ProgressDelay) ? command : null;

    internal static (string Label, MoVisualRole Role) Status(TerminalSessionSnapshot session,
        TerminalActiveCommandSnapshot? command, IStringLocalizer<TerminalUIResource> l)
    {
        if (command is not null)
            return command.CancellationRequested
                ? (l["States:CancellationRequested"], MoVisualRole.Warning)
                : (l["States:Running"], MoVisualRole.Info);
        if (session.LastExecutionFailure is not null) return (l["States:ExecutionFailed"], MoVisualRole.Error);
        return session.LastResult is { } result ? Status(result, l) : (l["States:Ready"], MoVisualRole.Neutral);
    }

    internal static (string Label, MoVisualRole Role) Status(TerminalCommandResultSnapshot result, IStringLocalizer<TerminalUIResource> l)
    {
        if (result.TimedOut) return (l["States:TimedOut"], MoVisualRole.Warning);
        if (result.Canceled) return (l["States:Canceled"], MoVisualRole.Warning);
        if (result.ExitCode != 0) return (l["States:Exited", result.ExitCode], MoVisualRole.Error);
        return (l["States:Completed"], MoVisualRole.Success);
    }

    internal static string Leaf(string path)
    {
        var clean = path.TrimEnd('/', '\\');
        if (clean.Length == 0 || (clean.Length == 2 && clean[1] == ':')) return path;
        return clean[(Math.Max(clean.LastIndexOf('/'), clean.LastIndexOf('\\')) + 1)..];
    }

    internal static double ElapsedSeconds(TerminalActiveCommandSnapshot command) =>
        Math.Max(0, (DateTimeOffset.UtcNow - command.StartedAt).TotalSeconds);
}
