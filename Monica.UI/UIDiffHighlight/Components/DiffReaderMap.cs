using System.Globalization;
using System.Text;
using Monica.UI.UIDiffHighlight.Models;

namespace Monica.UI.UIDiffHighlight.Components;

internal sealed class DiffReaderMap
{
    public DiffReaderMap(DiffHighlightResult result)
    {
        Lines = result.Lines;
        var hunks = new List<Hunk>();
        var gaps = new List<Interval>();
        var context = Math.Max(0, result.Options.ContextLines);
        for (var index = 0; index < Lines.Count;)
        {
            var start = index;
            var changed = Lines[index].Type != EDiffLineType.Unchanged;
            while (index < Lines.Count && (Lines[index].Type != EDiffLineType.Unchanged) == changed)
                index++;

            if (changed)
                hunks.Add(new(hunks.Count + 1, new(start, index)));
            else
            {
                var firstHidden = start == 0 ? start : start + Math.Min(context, index - start);
                var afterHidden = index == Lines.Count ? index : index - Math.Min(context, index - start);
                if (afterHidden - firstHidden > 2)
                    gaps.Add(new(firstHidden, afterHidden));
            }
        }

        Hunks = hunks;
        LargestHunk = hunks.MaxBy(hunk => hunk.Lines.Count);
        FoldedLines = hunks.Count > 0 ? gaps.Select(gap => new Range(gap.Start, gap.End)).ToArray() : [];
        NormalizedMatches = Lines.Count(line => line.Type == EDiffLineType.Unchanged && line.OldContent != line.NewContent);
        if (result.Options.Mode is EDiffHighlightMode.Character or EDiffHighlightMode.Mixed)
        {
            var limit = Math.Min(result.Options.MaxCharacterDiffLength, 1000);
            for (var index = 1; index < Lines.Count; index++)
            {
                var oldLine = Lines[index - 1];
                var newLine = Lines[index];
                if (oldLine.Type == EDiffLineType.Deleted && newLine.Type == EDiffLineType.Added &&
                    Math.Max(oldLine.OldContent.Length, newLine.NewContent.Length) > limit)
                {
                    CharacterFallbacks.Add(index - 1);
                    CharacterFallbacks.Add(index);
                }
            }
        }
        if (hunks.Count > 0 && result.Options.OutputFormat == EDiffOutputFormat.Html)
            Patch = CreatePatch(result.Statistics);
    }

    public IReadOnlyList<DiffLine> Lines { get; }
    public IReadOnlyList<Hunk> Hunks { get; }
    public Hunk? LargestHunk { get; }
    public IReadOnlyList<Range> FoldedLines { get; }
    public int NormalizedMatches { get; }
    public HashSet<int> CharacterFallbacks { get; } = [];
    public string? Patch { get; }

    public Hunk? HunkAt(int index) => Hunks.FirstOrDefault(hunk => hunk.Lines.Contains(index));

    public int? Locate(DiffPathTarget target)
    {
        foreach (var hunk in Hunks)
        {
            for (var index = hunk.Lines.Start; index < hunk.Lines.End; index++)
            {
                var line = Lines[index];
                if (target.OriginalLines?.Contains(line.OldLineNumber) == true
                    || target.UpdatedLines?.Contains(line.NewLineNumber) == true)
                    return index;
            }
        }

        return null;
    }

    public static bool ShowsLine(DiffLine line, EDiffDisplayMode display) => display switch
    {
        EDiffDisplayMode.NewOnly => line.NewLineNumber > 0,
        EDiffDisplayMode.OldOnly => line.OldLineNumber > 0,
        _ => true
    };

    public IEnumerable<int> Search(string term, EDiffDisplayMode display)
    {
        for (var index = 0; index < Lines.Count; index++)
        {
            var line = Lines[index];
            if ((display != EDiffDisplayMode.NewOnly && line.OldContent.Contains(term, StringComparison.OrdinalIgnoreCase))
                || (display != EDiffDisplayMode.OldOnly && line.NewContent.Contains(term, StringComparison.OrdinalIgnoreCase)))
                yield return index;
        }
    }

    private string CreatePatch(DiffStatistics statistics)
    {
        var oldCount = statistics.TotalOldLines;
        var newCount = statistics.TotalNewLines;
        var builder = new StringBuilder()
            .Append("--- original\n+++ updated\n")
            .Append(CultureInfo.InvariantCulture, $"@@ -{(oldCount > 0 ? 1 : 0)},{oldCount} +{(newCount > 0 ? 1 : 0)},{newCount} @@\n");

        foreach (var line in Lines)
        {
            switch (line.Type)
            {
                case EDiffLineType.Unchanged when line.OldContent == line.NewContent:
                    builder.Append(' ').Append(line.NewContent).Append('\n');
                    break;
                case EDiffLineType.Added:
                    builder.Append('+').Append(line.NewContent).Append('\n');
                    break;
                case EDiffLineType.Deleted:
                    builder.Append('-').Append(line.OldContent).Append('\n');
                    break;
                default:
                    builder.Append('-').Append(line.OldContent).Append('\n');
                    builder.Append('+').Append(line.NewContent).Append('\n');
                    break;
            }
        }

        return builder.ToString();
    }

    internal readonly record struct Interval(int Start, int End)
    {
        public int Count => End - Start;
        public bool Contains(int index) => index >= Start && index < End;
    }

    internal sealed record Hunk(int Number, Interval Lines);
}
