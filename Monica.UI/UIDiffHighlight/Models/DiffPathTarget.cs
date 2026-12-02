namespace Monica.UI.UIDiffHighlight.Models;

/// <summary>A one-based inclusive interval in one of the two admitted source documents.</summary>
public readonly record struct DiffSourceLines(int Start, int End)
{
    internal bool Contains(int line) => line > 0 && line >= Start && line <= End;
}

/// <summary>
/// A caller-defined change that can be located in the complete diff. Label is shown on the control,
/// while Path is the stable selection key and accessible identity. A missing side has no interval.
/// </summary>
public sealed record DiffPathTarget(
    string Path,
    string Label,
    EDiffLineType Kind,
    DiffSourceLines? OriginalLines,
    DiffSourceLines? UpdatedLines);
