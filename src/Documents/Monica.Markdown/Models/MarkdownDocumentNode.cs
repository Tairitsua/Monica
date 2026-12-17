namespace Monica.Markdown.Models;

/// <summary>A navigation entry in a scanned document group. The scanner orders siblings before publication.</summary>
public sealed class MarkdownDocumentNode
{
    private readonly List<MarkdownDocumentNode> _children = [];

    /// <summary>Creates a document or directory entry without children.</summary>
    public MarkdownDocumentNode(MarkdownDocumentNodeData data)
    {
        Data = data;
        Children = _children.AsReadOnly();
    }

    /// <summary>Metadata for this entry, including the document on leaf nodes.</summary>
    public MarkdownDocumentNodeData Data { get; internal set; }

    /// <summary>Immediate descendants in navigation order.</summary>
    public IReadOnlyList<MarkdownDocumentNode> Children { get; }

    /// <summary>Appends a new entry during tree construction and returns it.</summary>
    public MarkdownDocumentNode AddChild(MarkdownDocumentNodeData data)
    {
        var child = new MarkdownDocumentNode(data);
        _children.Add(child);
        return child;
    }

    internal void SortChildrenRecursive(Comparison<MarkdownDocumentNode> comparison)
    {
        _children.Sort(comparison);
        foreach (var child in _children) child.SortChildrenRecursive(comparison);
    }
}
