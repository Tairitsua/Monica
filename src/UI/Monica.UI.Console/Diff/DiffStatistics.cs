namespace Monica.UI.Diff;

/// <summary>Line counts across the complete comparison, independent of reader filters.</summary>
public sealed record DiffStatistics(int AddedLines, int DeletedLines, int ModifiedLines, int UnchangedLines)
{
    /// <summary>Changed logical rows. Each refined replacement counts once.</summary>
    public int TotalChanges => AddedLines + DeletedLines + ModifiedLines;
    /// <summary>Lines in the original document.</summary>
    public int TotalOldLines => DeletedLines + ModifiedLines + UnchangedLines;
    /// <summary>Lines in the updated document.</summary>
    public int TotalNewLines => AddedLines + ModifiedLines + UnchangedLines;
    /// <summary>Gets the precomputed count of rows of the requested kind.</summary>
    public int this[EDiffLineType kind] => kind switch
    {
        EDiffLineType.Added => AddedLines,
        EDiffLineType.Deleted => DeletedLines,
        EDiffLineType.Modified => ModifiedLines,
        EDiffLineType.Unchanged => UnchangedLines,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>Percentage of unchanged rows relative to the longer document.</summary>
    public double SimilarityPercentage => TotalOldLines == 0 && TotalNewLines == 0
        ? 100 : Math.Round(100d * UnchangedLines / Math.Max(TotalOldLines, TotalNewLines), 2);
}
