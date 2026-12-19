namespace Monica.UI.Diff;

/// <summary>
/// Compares text already authorized by its owner. Registered by AddUIConsole, with no standalone page or permission.
/// Both operations return a complete line comparison or <see cref="DiffResult.TooLarge"/>.
/// Cancellation throws <see cref="OperationCanceledException"/>.
/// </summary>
public interface IDiffHighlight
{
    /// <summary>Runs a comparison off the caller's thread. Pass the lifetime token of the owning visit.</summary>
    Task<DiffResult> HighlightAsync(string oldText, string newText, DiffOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>Runs a bounded comparison on the calling thread. Options default to an exact line comparison.</summary>
    DiffResult Highlight(string oldText, string newText, DiffOptions? options = null,
        CancellationToken cancellationToken = default);
}
