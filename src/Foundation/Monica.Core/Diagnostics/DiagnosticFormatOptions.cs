namespace Monica.Core.Diagnostics;

/// <summary>Limits for one diagnostic snapshot. Limits apply independently to each graph traversal.</summary>
public sealed class DiagnosticFormatOptions
{
    /// <summary>
    /// Maximum recursion depth. Default is 10.
    /// </summary>
    public int MaxDepth { get; init; } = 10;

    /// <summary>
    /// Maximum UTF-8 output size in bytes. Defaults to 1 MiB and must allow at least the four bytes of a JSON null.
    /// </summary>
    public int MaxOutputSizeBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// Maximum number of items to serialize from a collection. Default is 100.
    /// </summary>
    public int MaxCollectionItems { get; init; } = 100;

    /// <summary>
    /// Maximum string length before truncation. Default is 10000.
    /// </summary>
    public int MaxStringLength { get; init; } = 10000;

    /// <summary>
    /// Maximum number of properties to serialize from an object. Default is 50.
    /// </summary>
    public int MaxProperties { get; init; } = 50;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxDepth);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxOutputSizeBytes, 4);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxCollectionItems);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxStringLength);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxProperties);
    }
}
