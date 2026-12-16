using System.Net;
using System.Text;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Monica.UI.Shared.Components.Markdown;

internal static class MoMarkdownHeadingParser
{
    public static IReadOnlyList<MoMarkdownHeading> ExtractHeadings(MarkdownDocument document,
        Func<HeadingBlock, string?>? resolve = null, bool custom = false)
    {
        var headings = new List<MoMarkdownHeading>();
        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            var id = resolve is null ? BuildHeadingId(heading) : resolve(heading);
            if (id is null || heading.Inline is null) continue;
            var text = custom ? string.Concat(heading.Inline.Descendants<Inline>().Select(inline => inline switch
            {
                LiteralInline literal => literal.Content.ToString(),
                CodeInline code => code.Content,
                HtmlEntityInline entity => entity.Transcoded.ToString(),
                _ => ""
            })) : string.Concat(heading.Inline.OfType<LiteralInline>().Select(inline => inline.Content.ToString()));
            headings.Add(new(id, text, heading.Level) { ExplicitId = custom ? null : heading.TryGetAttributes()?.Id });
        }
        return headings;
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
