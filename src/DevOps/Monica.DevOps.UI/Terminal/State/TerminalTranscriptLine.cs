using System.Text.RegularExpressions;
using Monica.DevOps.Terminal.Models;

namespace Monica.DevOps.UI.Terminal.State;

/// <summary>Holds plain text for copying and separate, Razor-encoded spans for the transcript.</summary>
internal sealed partial class TerminalTranscriptLine(TerminalOutputLine frame, string text, int number, TerminalTurn? turn, string needle)
{
    internal TerminalOutputLine Frame { get; } = frame;
    internal string Text { get; } = text;
    internal int Number { get; } = number;
    internal TerminalTurn? Turn { get; } = turn;
    internal (string Text, string? Class)[] Parts { get; } = [.. Highlight(text, frame.Stream, needle)];

    [GeneratedRegex(@"\S+")]
    private static partial Regex CommandToken();

    [GeneratedRegex(@"\[(?:\d\d:\d\d:\d\d )?(?:INF|ERR|WRN)\]|""[^""]{1,120}""(?=\s*:)|\b(?:Degraded|Healthy|Unhealthy)\b")]
    private static partial Regex OutputToken();

    private static IEnumerable<(string Text, string? Class)> Highlight(string value, string stream, string query)
    {
        var start = 0;
        if (query.Length > 0)
        {
            for (var found = value.IndexOf(query, StringComparison.OrdinalIgnoreCase); found >= 0;
                 found = value.IndexOf(query, start, StringComparison.OrdinalIgnoreCase))
            {
                if (found > start) yield return (value[start..found], null);
                start = found + query.Length;
                yield return (value[found..start], "tm-mark");
            }
        }
        else if (stream is TerminalOutputStreams.Input or TerminalOutputStreams.Stdout)
        {
            var input = stream == TerminalOutputStreams.Input;
            var pattern = input ? CommandToken() : OutputToken();
            for (var match = pattern.Match(value); match.Success; match = match.NextMatch())
            {
                var token = match.Value;
                var style = input ? InputStyle(token, match.Index == 0) : OutputStyle(token);
                if (style is null) continue;
                if (match.Index > start) yield return (value[start..match.Index], null);
                yield return (token, style);
                start = match.Index + match.Length;
            }
        }
        if (start < value.Length) yield return (value[start..], null);
    }

    private static string? InputStyle(string token, bool first) => first ? "tx-executable"
        : token.StartsWith('-') ? "tx-flag"
        : token.StartsWith('/') || token.StartsWith("http://", StringComparison.Ordinal)
          || token.StartsWith("https://", StringComparison.Ordinal) ? "tx-path" : null;

    private static string OutputStyle(string token) => token switch
    {
        "Healthy" => "tx-executable",
        "Unhealthy" => "tx-failed",
        "Degraded" => "tx-notice",
        _ when token.EndsWith("ERR]", StringComparison.Ordinal) => "tx-failed",
        _ when token.EndsWith("WRN]", StringComparison.Ordinal) => "tx-notice",
        _ => "tx-path"
    };
}
