namespace Monica.UI.Shared.Components.Markdown;

/// <summary>
/// Represents a markdown heading that can be linked by URL fragment.
/// </summary>
public sealed record MoMarkdownHeading(
    string Id,
    string Title,
    int Level)
{
    /// <summary>Anchor explicitly declared by the author, when present. <see cref="Id"/> identifies the rendered heading.</summary>
    public string? ExplicitId { get; init; }

    /// <summary>The preferred URL fragment, retaining the rendered heading ID when no explicit anchor was declared.</summary>
    public string LocationId => ExplicitId ?? Id;
}
