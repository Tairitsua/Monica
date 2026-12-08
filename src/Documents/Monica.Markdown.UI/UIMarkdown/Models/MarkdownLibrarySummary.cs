using Monica.Markdown.Models;
using Monica.Tool.Algorithms.Trees;

namespace Monica.Markdown.UI.UIMarkdown.Models;

internal sealed record MarkdownTranslationRow(string Path, IReadOnlyDictionary<string, MarkdownDocument> Translations);

internal sealed record MarkdownLibraryParity(
    MarkdownDocumentGroup Group, IReadOnlyList<MarkdownTranslationRow> Rows, int Missing);

internal sealed record MarkdownFolderBucket(
    string? Label, int? Order, IReadOnlyList<MarkdownDocument> Documents);

internal sealed class MarkdownLibrarySummary(IReadOnlyList<MarkdownDocumentGroup> groups)
{
    public IReadOnlyList<MarkdownDocumentGroup> Groups { get; } = groups;
    public IReadOnlyList<MarkdownDocumentGroup> Valid { get; } = groups.Where(group => !group.HasConfigurationError).ToArray();
    public IReadOnlyList<MarkdownDocumentGroup> Faults { get; } = groups.Where(group => group.HasConfigurationError).ToArray();
    public int Readable { get; } = groups.Where(group => !group.HasConfigurationError).Sum(group => group.DocumentCount);
    public IReadOnlyList<MarkdownLibraryParity> Parity { get; } = groups
        .Where(group => !group.HasConfigurationError && group.IsMultilingual && group.Languages.Count > 1)
        .Select(BuildParity).ToArray();

    public int Missing => Parity.Sum(parity => parity.Missing);

    public static IEnumerable<MarkdownDocument> DocumentsInOrder(TreeNode<MarkdownDocumentNodeData>? node)
    {
        if (node is null) yield break;
        if (node.Data.Document is { } document) yield return document;

        foreach (var child in node.Children)
        foreach (var descendant in DocumentsInOrder(child))
            yield return descendant;
    }

    public static IReadOnlyList<MarkdownFolderBucket> Folders(TreeNode<MarkdownDocumentNodeData>? tree)
    {
        if (tree is null) return [];

        var buckets = tree.Children.Where(child => !child.Data.IsDocument)
            .Select(child => new MarkdownFolderBucket(child.Data.ResolvedDisplayName, child.Data.NavigationOrder,
                DocumentsInOrder(child).ToArray()))
            .Where(bucket => bucket.Documents.Count > 0)
            .ToList();
        var rootDocuments = tree.Children.Select(child => child.Data.Document).OfType<MarkdownDocument>().ToArray();
        if (rootDocuments.Length > 0) buckets.Add(new(null, null, rootDocuments));
        return buckets;
    }

    private static MarkdownLibraryParity BuildParity(MarkdownDocumentGroup group)
    {
        var paths = new Dictionary<string, Dictionary<string, MarkdownDocument>>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in group.Languages)
        foreach (var document in group.GetDocuments(language.Culture))
        {
            if (!paths.TryGetValue(document.NavigationRelativePath, out var translations))
                paths.Add(document.NavigationRelativePath, translations = new(StringComparer.OrdinalIgnoreCase));
            translations.TryAdd(language.Culture, document);
        }

        var rows = paths.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new MarkdownTranslationRow(pair.Key, pair.Value)).ToArray();
        return new(group, rows, rows.Sum(row => group.Languages.Count - row.Translations.Count));
    }
}
