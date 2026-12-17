namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Inline text and its original UTF-16 source range, including any inline code delimiters.</summary>
public sealed record MoMarkdownInlineContext(string Text, int Start, int End, bool InHeading, bool InLink, string? SectionAnchor);
