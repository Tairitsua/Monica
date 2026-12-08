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

    internal TerminalTranscriptView(TerminalSessionSnapshot session, string stream, string search, IStringLocalizer<TerminalUIResource> localizer)
    {
        SessionId = session.Id;
        Revision = session.Revision;
        Stream = stream;
        Search = search;
        var needle = search.Trim();
        var turns = new List<TerminalTurn>();
        var visible = new List<TerminalTranscriptLine>();
        TerminalTurn? turn = null;
        var commandNumber = 0;
        for (var index = 0; index < session.Output.Length; index++)
        {
            var frame = session.Output[index];
            if (frame.GetNotice()?.Kind != TerminalOutputNoticeKind.SessionTruncated)
            {
                if (frame.Stream == TerminalOutputStreams.Input || turn is null)
                {
                    turn = new(frame, frame.Stream == TerminalOutputStreams.Input ? ++commandNumber : 0);
                    turns.Add(turn);
                }
                turn.Add(frame);
            }

            var text = OutputText(frame, localizer);
            if (needle.Length > 0 && !text.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;

            MatchedCount++;
            if (_searchCounts.ContainsKey(frame.Stream)) _searchCounts[frame.Stream]++;
            if (stream == ALL || frame.Stream == stream)
                visible.Add(new(frame, text, index + 1, frame.GetNotice()?.Kind == TerminalOutputNoticeKind.SessionTruncated ? null : turn));
        }
        Turns = turns;
        Lines = visible;
        CommandTurnCount = commandNumber;
    }

    internal string SessionId { get; }
    internal long Revision { get; }
    internal string Stream { get; }
    internal string Search { get; }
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

    internal static IEnumerable<(string Text, bool Match)> Highlight(string text, string query)
    {
        if (query.Length == 0)
        {
            yield return (text, false);
            yield break;
        }
        var start = 0;
        for (var found = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); found >= 0;
            found = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase))
        {
            if (found > start) yield return (text[start..found], false);
            start = found + query.Length;
            yield return (text[found..start], true);
        }
        if (start < text.Length) yield return (text[start..], false);
    }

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

internal sealed class TerminalTurn(TerminalOutputLine firstFrame, int number)
{
    private readonly Dictionary<string, int> _counts = [];
    private bool _hasWarning;

    internal TerminalOutputLine FirstFrame { get; } = firstFrame;
    internal int Number { get; } = number;
    internal bool HasInput => Number != 0;
    internal int LineCount { get; private set; }
    internal int Count(string stream) => _counts.GetValueOrDefault(stream);

    internal MoVisualRole Role => Count(TerminalOutputStreams.Stderr) > 0 ? MoVisualRole.Error
        : _hasWarning ? MoVisualRole.Warning
        : Count(TerminalOutputStreams.System) > 0 && Count(TerminalOutputStreams.Stdout) == 0 ? MoVisualRole.Third
        : MoVisualRole.Info;

    internal void Add(TerminalOutputLine frame)
    {
        LineCount++;
        _counts[frame.Stream] = Count(frame.Stream) + 1;
        _hasWarning |= frame.GetNotice()?.Kind is TerminalOutputNoticeKind.TimedOut or TerminalOutputNoticeKind.Canceled;
    }
}

internal sealed record TerminalTranscriptLine(TerminalOutputLine Frame, string Text, int Number, TerminalTurn? Turn);
