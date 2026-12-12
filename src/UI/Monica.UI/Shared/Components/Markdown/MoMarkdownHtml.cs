using System.Globalization;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax.Inlines;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>Handles atomic raw HTML spans and shared Markdown URL and label rules.</summary>
internal static class MoMarkdownHtml
{
    private static readonly HashSet<string> VOID_TAGS = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
    };

    internal static HtmlInline? FindSpanEnd(HtmlInline opening)
    {
        var name = GetTagName(opening.Tag, out var closing);
        if (name is null || closing || IsStandalone(opening.Tag, name)) return null;

        var depth = 1;
        for (var sibling = opening.NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling is not HtmlInline html) continue;
            var siblingName = GetTagName(html.Tag, out closing);
            if (!string.Equals(name, siblingName, StringComparison.OrdinalIgnoreCase)) continue;

            if (closing)
            {
                if (--depth == 0) return html;
            }
            else if (!IsStandalone(html.Tag, name))
            {
                depth++;
            }
        }

        return null;
    }

    private static string? GetTagName(string tag, out bool closing)
    {
        closing = tag.Length > 1 && tag[1] == '/';
        var start = closing ? 2 : 1;
        if (tag.Length <= start || !char.IsAsciiLetter(tag[start])) return null;
        var end = start + 1;
        while (end < tag.Length && (char.IsAsciiLetterOrDigit(tag[end]) || tag[end] is '-' or ':' or '_'))
            end++;
        return tag[start..end];
    }

    private static bool IsStandalone(string tag, string name)
        => tag.EndsWith("/>", StringComparison.Ordinal) || VOID_TAGS.Contains(name);

    internal static string RenderSpan(HtmlInline start, HtmlInline end, MarkdownPipeline pipeline,
        Func<LinkInline, string?> resolveLink, Func<AutolinkInline, string?> resolveAutolink)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(writer);
        pipeline.Setup(renderer);
        // Use ordinary HTML for this span, but apply the same URL policy to Markdown links inside it.
        renderer.ObjectRenderers.Insert(0, new SpanLinkRenderer(resolveLink));
        renderer.ObjectRenderers.Insert(0, new SpanAutolinkRenderer(resolveAutolink));

        for (Inline? inline = start; inline is not null; inline = inline.NextSibling)
        {
            renderer.Write(inline);
            if (inline == end) break;
        }

        return writer.ToString();
    }

    internal static bool TryGetDetails(string html, out string content, out bool open)
    {
        content = string.Empty;
        open = false;
        var span = html.AsSpan().Trim();
        if (!span.StartsWith("<details", StringComparison.OrdinalIgnoreCase)
            || !span.EndsWith("</details>", StringComparison.OrdinalIgnoreCase))
            return false;

        var tagEnd = span.IndexOf('>');
        if (tagEnd < "<details".Length || tagEnd >= span.Length - "</details>".Length)
            return false;
        var attributes = span["<details".Length..tagEnd].Trim();
        // Preserve the common native disclosure forms; other authored attributes remain raw HTML.
        open = attributes.Equals("open", StringComparison.OrdinalIgnoreCase);
        if (!attributes.IsEmpty && !open) return false;

        var inner = span[(tagEnd + 1)..^"</details>".Length].Trim();
        if (!inner.StartsWith("<summary>", StringComparison.OrdinalIgnoreCase)
            && !inner.StartsWith("<summary ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!inner.Contains("</summary>", StringComparison.OrdinalIgnoreCase)) return false;

        content = inner.ToString();
        return true;
    }

    internal static string GetPlainText(ContainerInline container)
    {
        var text = new StringBuilder();
        AppendText(text, container);
        return text.ToString();
    }

    private static void AppendText(StringBuilder text, ContainerInline container)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal: text.Append(literal.Content.AsSpan()); break;
                case CodeInline code: text.Append(code.Content); break;
                case HtmlEntityInline entity: text.Append(entity.Transcoded.AsSpan()); break;
                case AutolinkInline link: text.Append(link.Url); break;
                case LineBreakInline: text.Append(' '); break;
                case ContainerInline nested: AppendText(text, nested); break;
            }
        }
    }

    internal static bool IsSafeUrl(string? url, bool restrictSchemes)
    {
        if (url is null) return false;

        var value = url.AsSpan().Trim();
        while (!value.IsEmpty && value[0] <= ' ') value = value[1..];
        var delimiter = value.IndexOfAny(":/?#");
        if (delimiter < 0 || value[delimiter] != ':') return true;

        // Browsers remove ASCII tabs and newlines when interpreting URL schemes.
        Span<char> normalized = stackalloc char["javascript".Length];
        var length = 0;
        foreach (var character in value[..delimiter])
        {
            if (character is '\t' or '\r' or '\n') continue;
            if (length == normalized.Length) return !restrictSchemes;
            normalized[length++] = character;
        }

        ReadOnlySpan<char> scheme = normalized[..length];
        if (restrictSchemes)
            return scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("https", StringComparison.OrdinalIgnoreCase);

        return !scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase)
            && !scheme.Equals("vbscript", StringComparison.OrdinalIgnoreCase)
            && !scheme.Equals("data", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SpanLinkRenderer(Func<LinkInline, string?> resolve) : HtmlObjectRenderer<LinkInline>
    {
        protected override void Write(HtmlRenderer renderer, LinkInline link)
        {
            var url = resolve(link);
            if (link.IsImage)
            {
                var alt = GetPlainText(link);
                if (url is null)
                {
                    renderer.WriteEscape(alt);
                    return;
                }

                renderer.Write("<img src=\"").WriteEscapeUrl(url).Write("\" alt=\"").WriteEscape(alt).Write('"');
                WriteTitle(renderer, link.Title);
                renderer.Write(" />");
                return;
            }

            if (url is not null)
            {
                renderer.Write("<a href=\"").WriteEscapeUrl(url).Write('"');
                WriteTitle(renderer, link.Title);
                renderer.Write('>');
            }

            renderer.WriteChildren(link);
            if (url is not null) renderer.Write("</a>");
        }

        private static void WriteTitle(HtmlRenderer renderer, string? title)
        {
            if (title is not null) renderer.Write(" title=\"").WriteEscape(title).Write('"');
        }
    }

    private sealed class SpanAutolinkRenderer(Func<AutolinkInline, string?> resolve) : HtmlObjectRenderer<AutolinkInline>
    {
        protected override void Write(HtmlRenderer renderer, AutolinkInline link)
        {
            var url = resolve(link);
            if (url is not null) renderer.Write("<a href=\"").WriteEscapeUrl(url).Write("\">");
            renderer.WriteEscape(link.Url);
            if (url is not null) renderer.Write("</a>");
        }
    }
}
