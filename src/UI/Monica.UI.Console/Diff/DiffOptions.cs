namespace Monica.UI.Diff;

/// <summary>Immutable comparison and presentation settings shared by a draft and its completed result.</summary>
public sealed record DiffOptions
{
    /// <summary>Defaults to line comparison. Character and mixed modes refine eligible replacements.</summary>
    public EDiffHighlightMode Mode { get; init; } = EDiffHighlightMode.Line;
    /// <summary>Format for on-demand serialization. HTML is the default interactive reader.</summary>
    public EDiffOutputFormat OutputFormat { get; init; } = EDiffOutputFormat.Html;
    /// <summary>Ignore leading and trailing whitespace when matching lines. Off by default.</summary>
    public bool IgnoreWhitespace { get; init; }
    /// <summary>Compare lines using ordinal case-insensitive matching. Off by default.</summary>
    public bool IgnoreCase { get; init; }
    /// <summary>Unchanged lines around changes when folding the reader. Defaults to three.</summary>
    public int ContextLines { get; init; } = 3;
    /// <summary>Maximum UTF-16 length per side for inline detail. Defaults to the upper bound of 1,000.</summary>
    public int MaxCharacterDiffLength { get; init; } = 1000;
}
