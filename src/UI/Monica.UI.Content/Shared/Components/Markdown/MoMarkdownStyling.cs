namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Underline policy for rendered Markdown links.</summary>
public enum MoMarkdownUnderline
{
    /// <summary>Underline only on hover and keyboard focus.</summary>
    Hover,
    /// <summary>Always display the underline.</summary>
    Always,
    /// <summary>Omit the underline. Keyboard focus remains visible.</summary>
    None
}

/// <summary>Controls table, link, and code-block presentation within Markdown.</summary>
public sealed class MoMarkdownStyling
{
    /// <summary>Table presentation.</summary>
    public TableStyling Table { get; } = new();

    /// <summary>Link presentation.</summary>
    public LinkStyling Link { get; } = new();

    /// <summary>Code-block copy controls. Syntax colors follow the active CSS theme.</summary>
    public CodeBlockStyling CodeBlock { get; } = new();

    /// <summary>Presentation options for semantic HTML tables.</summary>
    public sealed class TableStyling
    {
        /// <summary>Uses alternating row colors. Defaults to true.</summary>
        public bool IsStriped { get; set; } = true;

        /// <summary>Shows cell borders. Defaults to true.</summary>
        public bool IsBordered { get; set; } = true;

        /// <summary>Table shadow level, from 0 (flat) to 24. Defaults to 1.</summary>
        public int Elevation { get; set; } = 1;

        /// <summary>Optional minimum width of each cell in pixels.</summary>
        public int? CellMinWidth { get; set; }

        /// <summary>Uses compact row padding. Defaults to false.</summary>
        public bool Dense { get; set; }
    }

    /// <summary>Options controlling link appearance.</summary>
    public sealed class LinkStyling
    {
        /// <summary>Link underline behavior. Defaults to <see cref="MoMarkdownUnderline.Always"/>.</summary>
        public MoMarkdownUnderline Underline { get; set; } = MoMarkdownUnderline.Always;
    }

    /// <summary>Options controlling the built-in code-block copy action.</summary>
    public sealed class CodeBlockStyling
    {
        /// <summary>Shows a copy button for ordinary code blocks. Defaults to true.</summary>
        public bool CopyButton { get; set; } = true;

        /// <summary>Optional localized copy action label. Null uses the localized clipboard hint.</summary>
        public string? CopyButtonText { get; set; }
    }
}
