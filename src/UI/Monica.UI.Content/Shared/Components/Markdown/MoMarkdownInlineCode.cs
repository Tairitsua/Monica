namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Displays a path as inline code and copies its exact text on activation.</summary>
public sealed class MoMarkdownInlineCode : MoMarkdownCopyButton
{
    /// <inheritdoc />
    protected override bool Inline => true;
}
