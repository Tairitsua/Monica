using Monica.Markdown.Models;
using Monica.Tool.Algorithms.Trees;

namespace Monica.Markdown.UI.UIMarkdown.Support;

/// <summary>
/// Builds filtered tree view items for the markdown document navigation panel.
/// </summary>
public static class DocumentTreeItemBuilder
{
    /// <summary>
    /// Replaces the expanded path set with every directory path from the supplied tree.
    /// </summary>
    public static void ResetExpandedPaths(
        HashSet<string> expandedPaths,
        TreeNode<MarkdownDocumentNodeData>? node)
    {
        ArgumentNullException.ThrowIfNull(expandedPaths);

        expandedPaths.Clear();

        if (node is null)
        {
            return;
        }

        RegisterExpandedPaths(expandedPaths, node);
    }

    /// <summary>
    /// Builds tree items for rendering, optionally filtering by search text.
    /// </summary>
    public static List<DocumentTreeItem>? BuildTreeItems(
        TreeNode<MarkdownDocumentNodeData>? node,
        string? searchText,
        HashSet<string> expandedPaths,
        string currentPath = "",
        bool includeAllDescendants = false)
    {
        ArgumentNullException.ThrowIfNull(expandedPaths);

        if (node is null)
        {
            return null;
        }

        var items = new List<DocumentTreeItem>();
        foreach (var child in node.Children)
        {
            var childPath = string.IsNullOrWhiteSpace(currentPath)
                ? child.Data.Name
                : $"{currentPath}/{child.Data.Name}";
            var isMatched = includeAllDescendants || MatchesSearch(child, childPath, searchText);
            var shouldIncludeSubtree = includeAllDescendants || (!child.Data.IsDocument && isMatched);
            var childItems = BuildTreeItems(child, searchText, expandedPaths, childPath, shouldIncludeSubtree);

            if (!isMatched && childItems is null)
            {
                continue;
            }

            var shouldExpand = !string.IsNullOrWhiteSpace(searchText)
                ? !child.Data.IsDocument && (isMatched || childItems is not null)
                : expandedPaths.Contains(childPath);

            items.Add(new DocumentTreeItem(
                child.Data,
                child.Data.ResolvedDisplayName,
                childPath,
                childItems,
                shouldExpand));
        }

        return items.Count > 0 ? items : null;
    }

    /// <summary>
    /// Resolves the tree node that corresponds to the selected document.
    /// </summary>
    public static MarkdownDocumentNodeData? FindSelectedValue(
        TreeNode<MarkdownDocumentNodeData>? node,
        MarkdownDocument? selectedDocument)
    {
        if (node is null || selectedDocument is null)
        {
            return null;
        }

        foreach (var child in node.Children)
        {
            if (child.Data.Document is not null
                && string.Equals(
                    child.Data.Document.RelativePath,
                    selectedDocument.RelativePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return child.Data;
            }

            var nested = FindSelectedValue(child, selectedDocument);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void RegisterExpandedPaths(
        HashSet<string> expandedPaths,
        TreeNode<MarkdownDocumentNodeData> node,
        string currentPath = "")
    {
        foreach (var child in node.Children)
        {
            var childPath = string.IsNullOrWhiteSpace(currentPath)
                ? child.Data.Name
                : $"{currentPath}/{child.Data.Name}";

            if (!child.Data.IsDocument)
            {
                expandedPaths.Add(childPath);
                RegisterExpandedPaths(expandedPaths, child, childPath);
            }
        }
    }

    private static bool MatchesSearch(
        TreeNode<MarkdownDocumentNodeData> node,
        string currentPath,
        string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        if (node.Data.Name.Contains(searchText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (node.Data.ResolvedDisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (currentPath.Contains(searchText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return node.Data.Document is not null
               && (node.Data.Document.NavigationTitle.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                   || node.Data.Document.Title.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                   || node.Data.Document.NavigationRelativePath.Contains(searchText, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A filtered document or folder, including only the leaves visible to the current filter.</summary>
    public sealed class DocumentTreeItem(
        MarkdownDocumentNodeData value,
        string text,
        string path,
        List<DocumentTreeItem>? children,
        bool expanded)
    {
        /// <summary>Catalog node, also used to identify the selected document.</summary>
        public MarkdownDocumentNodeData Value { get; } = value;

        /// <summary>Stable folder or document key within the rendered tree.</summary>
        public string Path { get; } = path;

        /// <summary>Display title of the node.</summary>
        public string Text { get; } = text;

        /// <summary>Tracks folder expansion while the owning panel retains the expanded path set.</summary>
        public bool Expanded { get; set; } = expanded;

        /// <summary>Filtered child nodes. Documents have no children.</summary>
        public IReadOnlyList<DocumentTreeItem>? Children { get; } = children;

        /// <summary>Whether a folder can expand in the current filtered view.</summary>
        public bool HasChildren => Children?.Count > 0;

        /// <summary>Counts document leaves in this rendered subtree.</summary>
        public int DocumentCount { get; } = value.IsDocument ? 1 : children?.Sum(item => item.DocumentCount) ?? 0;
    }
}
