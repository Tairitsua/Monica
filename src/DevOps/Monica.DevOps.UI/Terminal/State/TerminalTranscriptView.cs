using Microsoft.Extensions.Localization;
using Monica.DevOps.UI.Localization;
using Monica.DevOps.Terminal.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.DevOps.UI.Terminal.State;

/// <summary>Session transcript projection passed between the Terminal workbench components.</summary>
public sealed class TerminalTranscriptView
{
    internal const string ALL = "all";
    internal static readonly string[] Streams =
        [TerminalOutputStreams.Input, TerminalOutputStreams.Stdout, TerminalOutputStreams.Stderr, TerminalOutputStreams.System];

    private readonly Dictionary<string, int> _searchCounts = Streams.ToDictionary(stream => stream, _ => 0);

    internal TerminalTranscriptView(TerminalSessionSnapshot session, string stream, string search, string? turnKey,
        IStringLocalizer<TerminalUIResource> localizer)
    {
        SessionId = session.Id;
        Revision = session.Revision;
        Stream = stream;
        Search = search;
        TurnKey = turnKey;
        var needle = search.Trim();
        var turns = new List<TerminalTurn>();
        var visible = new List<TerminalTranscriptLine>();
        var output = session.Output;
        var commandNumber = 0;
        var first = output.Length > 0 && output[0].GetNotice()?.Kind == TerminalOutputNoticeKind.SessionTruncated ? 1 : 0;
        for (var start = first; start < output.Length;)
        {
            var end = start + 1;
            while (end < output.Length && output[end].Stream != TerminalOutputStreams.Input) end++;
            // The buffer synthesizes its notice on read. Only actual frames advance the sequence as the tail moves.
            var sequence = session.RemovedOutputLines + start - first;
            var number = output[start].Stream == TerminalOutputStreams.Input ? ++commandNumber : 0;
            turns.Add(new(output.AsSpan(start, end - start), start, sequence, number));
            start = end;
        }

        Turns = turns;
        CommandTurnCount = commandNumber;
        SelectedIndex = turnKey is null ? -1 : turns.FindIndex(turn => turn.Key == turnKey);
        var turnIndex = SelectedIndex;
        var limit = Selected is { } selected ? selected.Start + selected.LineCount : output.Length;
        for (var index = Selected?.Start ?? 0; index < limit; index++)
        {
            if (turnIndex + 1 < turns.Count && turns[turnIndex + 1].Start == index) turnIndex++;
            var frame = output[index];
            var text = OutputText(frame, localizer);
            if (needle.Length > 0 && !text.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;

            MatchedCount++;
            if (_searchCounts.ContainsKey(frame.Stream)) _searchCounts[frame.Stream]++;
            if (stream == ALL || frame.Stream == stream)
                visible.Add(new(frame, text, index + 1, turnIndex < 0 ? null : turns[turnIndex], needle));
        }
        Lines = visible;
        CopyText = string.Join('\n', visible.Select(line => line.Text));
    }

    internal string SessionId { get; }
    internal long Revision { get; }
    internal string Stream { get; }
    internal string Search { get; }
    internal string CopyText { get; }
    internal string? TurnKey { get; }
    internal int SelectedIndex { get; }
    internal TerminalTurn? Selected => SelectedIndex < 0 ? null : Turns[SelectedIndex];
    internal bool IsScoped => IsFiltered || TurnKey is not null;
    internal IReadOnlyList<TerminalTurn> Turns { get; }
    internal IReadOnlyList<TerminalTranscriptLine> Lines { get; }
    internal int CommandTurnCount { get; }
    internal int MatchedCount { get; }
    internal bool IsFiltered => Stream != ALL || !string.IsNullOrWhiteSpace(Search);
    internal int Count(string stream) => stream == ALL ? MatchedCount : _searchCounts[stream];

    internal static string OutputText(TerminalOutputLine frame, IStringLocalizer<TerminalUIResource> l) => frame.GetNotice() switch
    {
        { Kind: TerminalOutputNoticeKind.SessionTruncated } notice => l["Output:SessionTruncated", notice.Count],
        { Kind: TerminalOutputNoticeKind.ResultTruncated } notice => l["Output:ResultTruncated", notice.Count],
        { Kind: TerminalOutputNoticeKind.DirectoryChanged } notice => l["Output:DirectoryChanged", notice.Path!],
        { Kind: TerminalOutputNoticeKind.DirectoryMissing } notice => l["Output:DirectoryMissing", notice.Path!],
        { Kind: TerminalOutputNoticeKind.TimedOut } notice => l["Output:TimedOut", notice.Count],
        { Kind: TerminalOutputNoticeKind.Canceled } => l["Output:Canceled"],
        _ => frame.Text
    };

    internal static MoVisualRole StreamRole(string stream) => stream switch
    {
        TerminalOutputStreams.Stdout => MoVisualRole.Info,
        TerminalOutputStreams.Stderr => MoVisualRole.Error,
        TerminalOutputStreams.System => MoVisualRole.Third,
        _ => MoVisualRole.Primary
    };

    internal static string StreamLabel(string stream, IStringLocalizer<TerminalUIResource> l, bool compact = false) => (stream, compact) switch
    {
        (TerminalOutputStreams.Input, true) => l["Streams:InputShort"],
        (TerminalOutputStreams.Stdout, true) => l["Streams:OutputShort"],
        (TerminalOutputStreams.Stderr, true) => l["Streams:ErrorShort"],
        (TerminalOutputStreams.System, true) => l["Streams:SystemShort"],
        (TerminalOutputStreams.Input, false) => l["Streams:Input"],
        (TerminalOutputStreams.Stdout, false) => l["Streams:Output"],
        (TerminalOutputStreams.Stderr, false) => l["Streams:Error"],
        (TerminalOutputStreams.System, false) => l["Streams:System"],
        _ => l["Streams:All"]
    };

    internal static string Cue(string stream) => stream switch
    {
        TerminalOutputStreams.Input => ">",
        TerminalOutputStreams.Stderr => "!",
        TerminalOutputStreams.System => "·",
        _ => " "
    };
}

internal sealed class TerminalTurn
{
    private const int MAX_MARKS = 36;

    internal TerminalTurn(ReadOnlySpan<TerminalOutputLine> frames, int start, long sequence, int number)
    {
        FirstFrame = frames[0];
        Number = number;
        Key = $"{FirstFrame.Timestamp.UtcTicks:x}-{sequence:x}";
        Start = start;
        LineCount = frames.Length;
        Marks = new MoVisualRole[Math.Min(MAX_MARKS, frames.Length)];
        var hasWarning = false;
        var hasStdout = false;
        var hasSystem = false;
        for (var i = 0; i < Marks.Length; i++)
        {
            // Cumulative boundaries partition the retained frames without losing a partial last group.
            var from = (int)((long)i * LineCount / Marks.Length);
            var to = (int)((long)(i + 1) * LineCount / Marks.Length);
            Marks[i] = TerminalTranscriptView.StreamRole(frames[from].Stream);
            foreach (var frame in frames[from..to])
            {
                if (frame.Stream == TerminalOutputStreams.Stderr)
                {
                    ErrorCount++;
                    Marks[i] = MoVisualRole.Error;
                }
                hasStdout |= frame.Stream == TerminalOutputStreams.Stdout;
                hasSystem |= frame.Stream == TerminalOutputStreams.System;
                hasWarning |= frame.GetNotice()?.Kind is TerminalOutputNoticeKind.TimedOut or TerminalOutputNoticeKind.Canceled;
            }
        }
        Role = ErrorCount > 0 ? MoVisualRole.Error : hasWarning ? MoVisualRole.Warning :
            hasSystem && !hasStdout ? MoVisualRole.Third : MoVisualRole.Info;
    }

    internal string Key { get; }
    internal TerminalOutputLine FirstFrame { get; }
    internal int Number { get; }
    internal bool HasInput => Number != 0;
    internal int Start { get; }
    internal int LineCount { get; }
    internal int ErrorCount { get; }
    internal MoVisualRole Role { get; }
    internal MoVisualRole[] Marks { get; }
}
