using Markdig.Syntax.Inlines;
using MudBlazor;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Controls the behavior and typography of rendered Markdown elements.</summary>
public sealed class MoMarkdownProps
{
    /// <summary>Link and image URL behavior.</summary>
    public LinkProps Link { get; } = new();

    /// <summary>Heading typography.</summary>
    public HeadingProps Heading { get; } = new();

    /// <summary>Paragraph typography.</summary>
    public BodyProps Body { get; } = new();

    /// <summary>Configures URL resolution and external navigation.</summary>
    public sealed class LinkProps
    {
        /// <summary>Optionally resolves a parsed, read-only link or image. Returning null suppresses its URL.</summary>
        public Func<LinkInline, string?>? OverrideUrl { get; set; }

        /// <summary>Opens HTTP(S) links in the current tab instead of a new tab. Defaults to false.</summary>
        public bool DisableTargetBlank { get; set; }
    }

    /// <summary>Configures the typography of semantic heading elements.</summary>
    public sealed class HeadingProps
    {
        /// <summary>Maps a heading's level typography to another variant without changing its HTML heading level.</summary>
        public Func<Typo, Typo>? OverrideTypo { get; set; }
    }

    /// <summary>Configures the typography of Markdown paragraphs.</summary>
    public sealed class BodyProps
    {
        /// <summary>Overrides the default <see cref="Typo.body1"/> paragraph typography.</summary>
        public Typo? OverrideTypo { get; set; }
    }
}
