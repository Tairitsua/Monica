using Monica.DevOps.Terminal.Models;

namespace Monica.DevOps.Terminal.Services.Support;

/// <summary>Retains a tail of raw frames. Materialize the notice only when a caller takes a snapshot.</summary>
internal sealed class TerminalOutputBuffer(int maximumLines)
{
    internal const int MAX_TEXT_CHARS = 2 * 1024 * 1024;
    private readonly Queue<TerminalOutputLine> _frames = new();
    private int _characters;
    internal long RemovedLines { get; private set; }

    internal void Add(TerminalOutputLine line)
    {
        if (maximumLines <= 0) return;
        _frames.Enqueue(line);
        _characters += line.Text.Length;
        while (_frames.Count > maximumLines || _characters > MAX_TEXT_CHARS ||
               (RemovedLines > 0 && _frames.Count == maximumLines))
        {
            _characters -= _frames.Dequeue().Text.Length;
            RemovedLines++;
        }
    }

    internal IEnumerable<TerminalOutputLine> Snapshot(TerminalOutputNoticeKind kind)
    {
        if (RemovedLines > 0)
        {
            var prefix = kind == TerminalOutputNoticeKind.SessionTruncated ? "Session output" : "Output";
            yield return new TerminalOutputLine
            {
                Text = $"{prefix} truncated. Removed {RemovedLines} earlier line(s).",
                Notice = new(kind, Count: RemovedLines)
            };
        }
        foreach (var line in _frames) yield return line;
    }

    internal void Clear()
    {
        _frames.Clear();
        _characters = 0;
        RemovedLines = 0;
    }
}
