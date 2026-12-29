using Monica.Profiling.MemoryDiagnostics.Models;

namespace Monica.Profiling.UI.MemoryDiagnostics.Support;

/// <summary>Two readings of one GC report. Process snapshots and the session baseline are independent.</summary>
internal sealed class HeapComposition
{
    public HeapComposition(GcDetails gc)
    {
        // The capture enumerates GenerationInfo by index, including the large and pinned object heaps.
        // An incomplete report cannot supply a pre-GC total or attribute the whole heap to generations.
        var rows = gc.GenerationDetails;
        var complete = rows.Count >= 5 && rows.Select((row, index) => row.Generation == index).All(valid => valid)
            && rows.Sum(row => row.SizeAfterBytes) == gc.HeapSizeBytes
            && rows.Sum(row => row.FragmentationAfterBytes) == gc.FragmentedBytes;
        var previous = complete ? rows.Sum(row => row.SizeBeforeBytes) : 0;
        Scale = Math.Max(1, Math.Max(previous, Math.Max(gc.HeapSizeBytes, gc.CommittedBytes)));
        After = new(new(gc.HeapSizeBytes, gc.FragmentedBytes), Scale, Math.Max(0, gc.CommittedBytes - gc.HeapSizeBytes),
            complete ? rows.Select(row => new HeapRow(row.Generation, new(row.SizeAfterBytes, row.FragmentationAfterBytes))).ToArray() : []);
        if (!complete) return;

        Before = new(new(previous, rows.Sum(row => row.FragmentationBeforeBytes)), Scale, null,
            rows.Select(row => new HeapRow(row.Generation, new(row.SizeBeforeBytes, row.FragmentationBeforeBytes))).ToArray());
    }

    public long Scale { get; }
    public HeapPhase? Before { get; }
    public HeapPhase After { get; }
    public double? PercentagePoints => After.Total.Rate - Before?.Total.Rate;
}

internal readonly record struct HeapReading(long Size, long Gaps)
{
    public double? Rate => Size > 0 ? 100d * Gaps / Size : null;

    public long Amount(string measure) => measure switch
    {
        "heap" => Size,
        "occupied" => Size - Gaps,
        _ => Gaps
    };
}

internal sealed record HeapRow(int Generation, HeapReading Reading)
{
    public string Target => MemoryAnalysisAssessment.GenerationTarget(Generation);
    public string Group => Generation > 2 ? "large" : "used";
}

internal sealed class HeapPhase(HeapReading total, long scale, long? reserve, IReadOnlyList<HeapRow> rows)
{
    private HeapProjection? _projection;
    public HeapProjection Projection => _projection ??= new(this);
    public HeapReading Total => total;
    public long Scale => scale;
    public IReadOnlyList<HeapRow> Rows => rows;
    public HeapRow? Peak => Rows.MaxBy(row => row.Reading.Gaps);

    public IEnumerable<(string Group, long Bytes)> Legend()
    {
        if (Rows.Count == 0)
            yield return ("live", Total.Size - Total.Gaps);
        else
            foreach (var group in new[] { "used", "large" })
                yield return (group, Rows.Where(row => row.Group == group).Sum(row => row.Reading.Amount("occupied")));
        yield return ("gaps", Total.Gaps);
        if (reserve.HasValue) yield return ("spare", reserve.Value);
    }

    public IEnumerable<(string Group, long Bytes, HeapRow? Row)> Segments()
    {
        if (Rows.Count == 0)
        {
            yield return ("live", Total.Size - Total.Gaps, null);
            yield return ("gaps", Total.Gaps, null);
        }
        foreach (var row in Rows)
        {
            yield return (row.Group, row.Reading.Amount("occupied"), row);
            yield return ("gaps", row.Reading.Gaps, row);
        }

        if (reserve.HasValue) yield return ("spare", reserve.Value, null);
        yield return ("available", Scale - Total.Size - reserve.GetValueOrDefault(), null);
    }
}

/// <summary>Net byte changes use after minus before, the inverse of GcGenerationDetails.CollectedBytes.</summary>
internal readonly record struct HeapChange(long Before, long After, long Start = 0)
{
    public long Delta => After - Before;
    public long End => Start + Delta;

    public static HeapChange[] Steps(HeapPhase before, HeapPhase after, string measure)
    {
        var changes = new HeapChange[before.Rows.Count];
        long subtotal = 0;
        for (var i = 0; i < changes.Length; i++)
        {
            changes[i] = new(before.Rows[i].Reading.Amount(measure), after.Rows[i].Reading.Amount(measure), subtotal);
            subtotal = changes[i].End;
        }
        return changes;
    }
}
