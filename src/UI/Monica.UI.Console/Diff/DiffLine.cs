namespace Monica.UI.Diff;

/// <summary>A logical row with the original, unnormalized text. Line numbers are one-based, or zero for the absent side.</summary>
public sealed record DiffLine(EDiffLineType Type, string OldContent, string NewContent,
    int OldLineNumber, int NewLineNumber, IReadOnlyList<DiffCharacterRange>? CharacterDiffs = null);

/// <summary>A changed span in the old (deleted) or new (added) text. Start and length use UTF-16 code units.</summary>
public sealed record DiffCharacterRange(EDiffLineType Type, int Start, int Length, string Content);
