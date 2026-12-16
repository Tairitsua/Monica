using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.WebUtilities;

namespace Monica.Markdown.UI.UIMarkdown.Models;

/// <summary>
/// Represents the shareable URL state of the markdown viewer page.
/// </summary>
public sealed record MarkdownViewerLocation(
    string? GroupKey = null,
    string? DocumentRelativePath = null,
    string? AnchorId = null,
    string? Culture = null)
{
    /// <summary>Rooted route template for registration. Generate links with <see cref="ToRelativeUri"/>.</summary>
    public const string PAGE_URL = "/markdown-docs";

    private const string GROUP_QUERY_KEY = "group";
    private const string DOCUMENT_QUERY_KEY = "document";
    private const string CULTURE_QUERY_KEY = "culture";

    /// <summary>Whether the URL opens the library atlas instead of the article view.</summary>
    public bool IsAtlas { get; init; }

    /// <summary>The optional quick filter for the active library's document tree.</summary>
    public string? TreeFilter { get; init; }

    /// <summary>The query used to restore the selected full-text match in the article.</summary>
    public string? SearchHit { get; init; }

    /// <summary>
    /// Creates the markdown viewer state from an absolute URI.
    /// </summary>
    public static MarkdownViewerLocation FromAbsoluteUri(string absoluteUri)
    {
        var uri = new Uri(absoluteUri, UriKind.Absolute);
        var query = QueryHelpers.ParseQuery(uri.Query);

        return new MarkdownViewerLocation(
            GetQueryValue(query, GROUP_QUERY_KEY),
            GetQueryValue(query, DOCUMENT_QUERY_KEY),
            NormalizeAnchorId(uri.Fragment),
            GetQueryValue(query, CULTURE_QUERY_KEY))
        {
            IsAtlas = string.Equals(GetQueryValue(query, "view"), "atlas", StringComparison.Ordinal),
            TreeFilter = GetQueryValue(query, "q"),
            SearchHit = GetQueryValue(query, "hit")
        };
    }

    /// <summary>
    /// Builds a link relative to the application base URI, preserving any host path prefix.
    /// </summary>
    public string ToRelativeUri()
    {
        var query = new Dictionary<string, string?>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(GroupKey))
        {
            query[GROUP_QUERY_KEY] = GroupKey;
        }

        if (!string.IsNullOrWhiteSpace(DocumentRelativePath))
        {
            query[DOCUMENT_QUERY_KEY] = DocumentRelativePath;
        }

        if (!string.IsNullOrWhiteSpace(Culture))
        {
            query[CULTURE_QUERY_KEY] = Culture;
        }

        if (IsAtlas) query["view"] = "atlas";
        if (!string.IsNullOrWhiteSpace(TreeFilter)) query["q"] = TreeFilter;
        if (!string.IsNullOrWhiteSpace(SearchHit)) query["hit"] = SearchHit;

        var route = PAGE_URL[1..];
        var uri = query.Count == 0 ? route : QueryHelpers.AddQueryString(route, query);
        return string.IsNullOrWhiteSpace(AnchorId)
            ? uri
            : $"{uri}#{Uri.EscapeDataString(AnchorId)}";
    }

    /// <summary>
    /// Converts a local markdown document link into a markdown viewer route.
    /// </summary>
    /// <param name="groupKey">The current document group key.</param>
    /// <param name="currentDocumentRelativePath">The current document path relative to the group root.</param>
    /// <param name="currentCulture">
    /// The culture root that owns the current document when the document is
    /// rendered from a multilingual markdown group.
    /// </param>
    /// <param name="originalUrl">The markdown link URL as authored in the document.</param>
    /// <returns>
    /// An application-relative viewer link for a local document or heading, otherwise <see langword="null" />.
    /// </returns>
    public static string? TryResolveDocumentLink(
        string? groupKey,
        string? currentDocumentRelativePath,
        string? currentCulture,
        string? originalUrl)
    {
        if (string.IsNullOrWhiteSpace(groupKey)
            || string.IsNullOrWhiteSpace(currentDocumentRelativePath)
            || string.IsNullOrWhiteSpace(originalUrl))
            return null;

        // A bare fragment resolves against the document's base element, which points at the app root.
        string? anchorId;
        string? resolvedDocumentRelativePath;
        if (originalUrl.TrimStart().StartsWith('#'))
        {
            anchorId = NormalizeAnchorId(originalUrl);
            resolvedDocumentRelativePath = currentDocumentRelativePath;
        }
        else
        {
            if (!TryParseRelativeMarkdownLink(originalUrl, out var targetDocumentRelativePath, out anchorId))
                return null;
            resolvedDocumentRelativePath = ResolveDocumentRelativePath(currentDocumentRelativePath, targetDocumentRelativePath);
        }

        if (string.IsNullOrWhiteSpace(resolvedDocumentRelativePath))
        {
            return null;
        }

        var viewerRelativePath = StripLanguageRoot(resolvedDocumentRelativePath, currentCulture);
        if (string.IsNullOrWhiteSpace(viewerRelativePath))
        {
            return null;
        }

        return new MarkdownViewerLocation(
            groupKey,
            viewerRelativePath,
            anchorId,
            currentCulture).ToRelativeUri();
    }

    private static string? GetQueryValue(IReadOnlyDictionary<string, Microsoft.Extensions.Primitives.StringValues> query, string key)
    {
        if (!query.TryGetValue(key, out var values))
        {
            return null;
        }

        var value = values.Count > 0 ? values[0] : null;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static bool TryParseRelativeMarkdownLink(
        string originalUrl,
        [NotNullWhen(true)] out string? targetDocumentRelativePath,
        out string? anchorId)
    {
        targetDocumentRelativePath = null;
        anchorId = null;

        var trimmed = originalUrl.Trim();
        if (trimmed.StartsWith('/')
            || Path.IsPathRooted(trimmed)
            || Uri.TryCreate(trimmed, UriKind.Absolute, out _))
        {
            return false;
        }

        var queryIndex = trimmed.IndexOf('?');
        if (queryIndex >= 0)
        {
            return false;
        }

        var fragmentIndex = trimmed.IndexOf('#');
        var pathPart = fragmentIndex >= 0 ? trimmed[..fragmentIndex] : trimmed;
        if (string.IsNullOrWhiteSpace(pathPart)
            || !pathPart.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        targetDocumentRelativePath = Uri.UnescapeDataString(pathPart.Replace('\\', '/'));
        anchorId = fragmentIndex >= 0
            ? NormalizeAnchorId(trimmed[(fragmentIndex + 1)..])
            : null;

        return !string.IsNullOrWhiteSpace(targetDocumentRelativePath);
    }

    private static string? ResolveDocumentRelativePath(
        string currentDocumentRelativePath,
        string targetDocumentRelativePath)
    {
        var resolvedSegments = SplitAndNormalizeSegments(currentDocumentRelativePath);
        if (resolvedSegments.Count > 0)
        {
            resolvedSegments.RemoveAt(resolvedSegments.Count - 1);
        }

        foreach (var segment in SplitAndNormalizeSegments(targetDocumentRelativePath))
        {
            if (segment is "." or "")
            {
                continue;
            }

            if (segment == "..")
            {
                if (resolvedSegments.Count == 0)
                {
                    return null;
                }

                resolvedSegments.RemoveAt(resolvedSegments.Count - 1);
                continue;
            }

            resolvedSegments.Add(segment);
        }

        return resolvedSegments.Count == 0
            ? null
            : string.Join('/', resolvedSegments);
    }

    private static string? StripLanguageRoot(string resolvedRelativePath, string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return resolvedRelativePath;
        }

        var segments = SplitAndNormalizeSegments(resolvedRelativePath);
        if (segments.Count < 2
            || !string.Equals(segments[0], culture, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return string.Join('/', segments.Skip(1));
    }

    private static List<string> SplitAndNormalizeSegments(string relativePath)
    {
        return relativePath
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(static segment => Uri.UnescapeDataString(segment.Trim()))
            .Where(static segment => segment.Length > 0)
            .ToList();
    }

    private static string? NormalizeAnchorId(string? fragment)
    {
        if (string.IsNullOrWhiteSpace(fragment))
        {
            return null;
        }

        var anchorId = Uri.UnescapeDataString(fragment.Trim());
        if (anchorId.StartsWith('#'))
        {
            anchorId = anchorId[1..];
        }

        return string.IsNullOrWhiteSpace(anchorId) ? null : anchorId;
    }
}
