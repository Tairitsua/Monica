using System.Net;
using System.Text;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Monica.UI.Shared.Components.Markdown;

internal static class MoMarkdownHeadingParser
{
    public static IReadOnlyList<MoMarkdownHeading> ExtractHeadings(MarkdownDocument document)
    {
        if (document.Count == 0)
        {
            return [];
        }

        var headings = new List<MoMarkdownHeading>();
        CollectHeadings(document, headings);
        return headings;
    }

    private static void CollectHeadings(ContainerBlock container, ICollection<MoMarkdownHeading> headings)
    {
        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock heading:
                {
                    var parsedHeading = CreateHeading(heading);
                    if (parsedHeading is not null)
                    {
                        headings.Add(parsedHeading);
                    }

                    break;
                }
                case ContainerBlock nestedContainer:
                    CollectHeadings(nestedContainer, headings);
                    break;
            }
        }
    }

    private static MoMarkdownHeading? CreateHeading(HeadingBlock heading)
    {
        var id = BuildHeadingId(heading);
        if (id is null)
        {
            return null;
        }

        var text = string.Concat(heading.Inline!.OfType<LiteralInline>().Select(inline => inline.Content.ToString()));
        return new MoMarkdownHeading(id, text, heading.Level) { ExplicitId = heading.TryGetAttributes()?.Id };
    }

    internal static string? BuildHeadingId(HeadingBlock heading)
    {
        if (heading.Inline is null)
        {
            return null;
        }

        // The document reader resolves these IDs separately from authored anchor aliases.
        var idBuilder = new StringBuilder();

        foreach (var inline in heading.Inline)
        {
            if (inline is not LiteralInline literalInline || literalInline.Content.IsEmpty)
            {
                continue;
            }

            AppendHeadingIdSegment(idBuilder, literalInline.Content.AsSpan());
        }

        return idBuilder.Length == 0 ? null : WebUtility.UrlEncode(idBuilder.ToString());
    }

    private static void AppendHeadingIdSegment(StringBuilder builder, ReadOnlySpan<char> text)
    {
        var remaining = text;
        while (!remaining.IsEmpty)
        {
            var spaceIndex = remaining.IndexOf(' ');
            if (spaceIndex < 0)
            {
                AppendLowerInvariant(builder, remaining);
                break;
            }

            if (spaceIndex > 0)
            {
                AppendLowerInvariant(builder, remaining[..spaceIndex]);
                builder.Append('-');
            }

            remaining = remaining[(spaceIndex + 1)..];
        }
    }

    private static void AppendLowerInvariant(StringBuilder builder, ReadOnlySpan<char> segment)
    {
        foreach (var character in segment)
        {
            builder.Append(char.ToLowerInvariant(character));
        }
    }
}
