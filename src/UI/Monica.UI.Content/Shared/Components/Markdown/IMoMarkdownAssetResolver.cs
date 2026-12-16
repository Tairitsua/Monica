namespace Monica.UI.Shared.Components.Markdown;

/// <summary>
/// Optionally resolves Markdown URLs for the current scope. Register the service in DI for
/// <see cref="MoMarkdown"/> or omit it to keep the original URLs. The renderer validates the final destination.
/// </summary>
public interface IMoMarkdownAssetResolver
{
    /// <summary>
    /// Resolves a markdown URL for rendering.
    /// </summary>
    /// <param name="originalUrl">The original markdown URL.</param>
    /// <param name="isImage">Whether the URL belongs to an image node.</param>
    /// <param name="scopeKey">An optional logical scope key for the current markdown document.</param>
    /// <param name="documentRelativePath">The current markdown document path relative to its logical scope.</param>
    /// <param name="documentCulture">
    /// The culture root that owns the current markdown document when the
    /// document participates in a multilingual markdown group.
    /// </param>
    /// <returns>The URL to render, or null to keep only the label or alt text.</returns>
    string? ResolveUrl(
        string? originalUrl,
        bool isImage,
        string? scopeKey,
        string? documentRelativePath,
        string? documentCulture);
}
