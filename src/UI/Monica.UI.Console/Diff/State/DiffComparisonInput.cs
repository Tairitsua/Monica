namespace Monica.UI.Diff.State;

/// <summary>Immutable inputs for one comparison. Equality compares complete fields, including presentation settings.</summary>
public sealed record DiffComparisonInput(string OriginText, string NewText, DiffOptions Options)
{
    /// <summary>Whether both drafts are empty, independent of comparison settings.</summary>
    public bool IsEmpty => OriginText.Length == 0 && NewText.Length == 0;
}
