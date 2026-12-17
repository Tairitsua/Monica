using Markdig.Syntax.Inlines;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Visual text roles. Mapping a heading changes its presentation, never its semantic level.</summary>
public enum MoMarkdownTypography
{
    /// <summary>Standard paragraph text, sized by its container.</summary>
    Body,
    /// <summary>First-level heading.</summary>
    Heading1,
    /// <summary>Second-level heading.</summary>
    Heading2,
    /// <summary>Third-level heading.</summary>
    Heading3,
    /// <summary>Fourth-level heading.</summary>
    Heading4,
    /// <summary>Fifth-level heading.</summary>
    Heading5,
    /// <summary>Sixth-level heading.</summary>
    Heading6,
    /// <summary>Compact body text.</summary>
    Small
}

/// <summary>Controls the behavior and typography of rendered Markdown elements.</summary>
public sealed class MoMarkdownProps
{
    /// <summary>Link and image URL behavior.</summary>
    public LinkProps Link { get; } = new();

    /// <summary>Heading typography.</summary>
    public HeadingProps Heading { get; } = new();

    /// <summary>Paragraph typography.</summary>
    public BodyProps Body { get; } = new();

    /// <summary>
    /// Composes the author's URL override with an optional host asset resolver, preserving deliberate null results.
    /// Embedded renderers can use this helper to apply the same document context as <see cref="MoMarkdown"/>.
    /// Without a resolver, returns the original options. Neither the options nor the parsed links are modified.
    /// </summary>
    public static MoMarkdownProps? ForDocument(
        MoMarkdownProps? source,
        IMoMarkdownAssetResolver? resolver,
        string? scopeKey,
        string? documentRelativePath,
        string? documentCulture = null)
    {
        if (resolver is null) return source;
        return new MoMarkdownProps
        {
            Link =
            {
                DisableTargetBlank = source?.Link.DisableTargetBlank ?? false,
                OverrideUrl = Resolve
            },
            Heading = { OverrideTypo = source?.Heading.OverrideTypo },
            Body = { OverrideTypo = source?.Body.OverrideTypo }
        };

        string? Resolve(LinkInline link)
        {
            var url = source?.Link.OverrideUrl is { } transform ? transform(link) : link.GetDynamicUrl?.Invoke() ?? link.Url;
            return url is null ? null : resolver.ResolveUrl(url, link.IsImage, scopeKey, documentRelativePath, documentCulture);
        }
    }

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
        public Func<MoMarkdownTypography, MoMarkdownTypography>? OverrideTypo { get; set; }
    }

    /// <summary>Configures the typography of Markdown paragraphs.</summary>
    public sealed class BodyProps
    {
        /// <summary>Overrides the default <see cref="MoMarkdownTypography.Body"/> paragraph typography.</summary>
        public MoMarkdownTypography? OverrideTypo { get; set; }
    }
}
