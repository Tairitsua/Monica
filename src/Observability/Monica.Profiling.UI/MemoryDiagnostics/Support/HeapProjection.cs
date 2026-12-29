using System.Text;
using static System.FormattableString;

namespace Monica.Profiling.UI.MemoryDiagnostics.Support;

/// <summary>Equal-area tiles encode quantities only. Batch paths per interval so tiny regions remain in the ledger.</summary>
internal sealed class HeapProjection
{
    public const int CELL_COUNT = 32 * 16;

    public sealed record Segment(string Group, long Bytes, HeapRow? Row, string Top, string Left, string Right, string Cuts);
    public sealed record Pin(HeapRow Row, bool Right, string X, string Y, string Line);

    public IReadOnlyList<Segment> Segments { get; }
    public IReadOnlyList<Pin> Pins { get; }

    public HeapProjection(HeapPhase phase)
    {
        var segments = new List<Segment>();
        var spans = new Dictionary<int, (int Start, int End)>();
        long total = 0;
        var start = 0;
        foreach (var (group, bytes, row) in phase.Segments())
        {
            if (bytes <= 0) continue;
            total += bytes;
            // Round boundaries only. Independently rounding lengths can leave holes or overrun the plate.
            var end = (int)Math.Round(total / (double)phase.Scale * CELL_COUNT, MidpointRounding.AwayFromZero);
            if (row is not null)
            {
                var first = spans.TryGetValue(row.Generation, out var span) ? span.Start : start;
                spans[row.Generation] = (first, end);
            }
            if (start == end) continue;
            var height = group is "spare" or "available" ? 3 : 15;
            var top = new StringBuilder();
            var left = new StringBuilder();
            var right = new StringBuilder();
            var cuts = new StringBuilder();
            for (var cell = start; cell < end; cell++)
            {
                var column = cell / 16;
                var depth = cell % 16;
                var x = 52 + (column + depth) * 11.6;
                var y = 178 - column * 4.6 + depth * 5.4 - height;
                var move = Invariant($"M{x:0.#} {y:0.#}");
                top.Append(move).Append("l11-4.35 11 5.12-11 4.35Z");
                if (column == 0) left.Append(move).Append("l11 5.12v").Append(height).Append("l-11-5.12Z");
                if (depth == 15) right.Append(Invariant($"M{x + 11:0.#} {y + 5.12:0.#}l11-4.35v{height}l-11 4.35Z"));
                if (group == "gaps") cuts.Append(Invariant($"M{x + 6:0.#} {y - .2:0.#}l10 1.2"));
            }
            segments.Add(new(group, bytes, row, top.ToString(), left.ToString(), right.ToString(), cuts.ToString()));
            start = end;
        }

        segments.Reverse();
        Segments = segments;
        // Only the two largest regions above the label-fit threshold have space for leaders.
        Pins = phase.Rows.Where(row => row.Reading.Size > phase.Scale * .086)
            .OrderByDescending(row => row.Reading.Size).Take(2).OrderBy(row => row.Generation)
            .Select((row, index) =>
            {
                var span = spans[row.Generation];
                var column = (span.Start + span.End) / 32d;
                var depth = index == 0 ? 4.8 : 11.6;
                var x = Invariant($"{52 + (column + depth) * 11.6:0.#}");
                var y = Invariant($"{163 - column * 4.6 + depth * 5.4:0.#}");
                return new Pin(row, index != 0, x, y, $"M{x} {y}" + (index == 0 ? "V51 H160" : "V221 H481"));
            }).ToArray();
    }
}
