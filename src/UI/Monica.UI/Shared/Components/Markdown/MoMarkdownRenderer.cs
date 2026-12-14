using System.Globalization;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Monica.UI.Shared.Components.Visual;
using MudBlazor;
using Block = Markdig.Syntax.Block;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>
/// Renders a cached, read-only Markdig document as Blazor elements and shared Monica components.
/// </summary>
public class MoMarkdownRenderer : ComponentBase
{
    private static readonly MarkdownPipeline DEFAULT_PIPELINE = CreatePipeline(disableHtml: true);
    private static readonly MarkdownPipeline TRUSTED_PIPELINE = CreatePipeline(disableHtml: false);
    private static readonly MoMarkdownStyling DEFAULT_STYLING = new();

    private MarkdownDocument? _document;
    private string? _parsedValue;
    private MarkdownPipeline? _parsedPipeline;
    private IReadOnlyList<MoMarkdownHeading> _headings = [];

    /// <summary>Raw Markdown source.</summary>
    [Parameter] public string? Value { get; set; }

    /// <summary>
    /// Optional reusable parsing pipeline. Omit auto-identifiers to distinguish authored heading aliases.
    /// </summary>
    [Parameter] public MarkdownPipeline? MarkdownPipeline { get; set; }

    /// <summary>
    /// Defaults to true. Renders raw HTML as text and limits resolved Markdown URLs to relative references
    /// and HTTP(S). Set to false only for trusted documents.
    /// Custom pipelines should also disable HTML parsing to retain Markdown semantics around HTML tags.
    /// </summary>
    [Parameter] public bool DisableHtml { get; set; } = true;

    /// <summary>Optional link and typography behavior.</summary>
    [Parameter] public MoMarkdownProps? Props { get; set; }

    /// <summary>Optional table, link, and code block styling.</summary>
    [Parameter] public MoMarkdownStyling? Styling { get; set; }

    /// <summary>Renders Mermaid fences as interactive diagrams. Defaults to true.</summary>
    [Parameter] public bool EnableMermaid { get; set; } = true;

    /// <summary>Uses a framed treatment for Mermaid previews and their reader.</summary>
    [Parameter] public bool FrameMermaidReader { get; set; }

    /// <summary>Host-owned flowchart aliases, accessible labels, and trusted kind icons.</summary>
    [Parameter] public IReadOnlyDictionary<string, MoMermaidNode>? MermaidNodes { get; set; }

    /// <summary>Activates a host-owned diagram node without evaluating authored JavaScript.</summary>
    [Parameter] public EventCallback<string> MermaidNodeActivated { get; set; }

    /// <summary>Enables copying recognizable file paths outside links and raw HTML spans. Defaults to true.</summary>
    [Parameter] public bool EnableCodeCopy { get; set; } = true;

    /// <summary>Optional localized command label above ordinary fenced code blocks.</summary>
    [Parameter] public string? FencedCodeCopyLabel { get; set; }

    /// <summary>Reports changed headings from the same document used to render the content.</summary>
    [Parameter] public EventCallback<IReadOnlyList<MoMarkdownHeading>> HeadingsChanged { get; set; }

    /// <summary>
    /// Optionally renders a non-image Markdown link before URL resolution. Templates own destination validation.
    /// Return null for ordinary rendering.
    /// </summary>
    [Parameter] public Func<MoMarkdownLink, RenderFragment?>? LinkTemplate { get; set; }

    /// <summary>Intercepts default Markdown link navigation with the resolved, permitted URL.</summary>
    [Parameter] public EventCallback<string> OnLinkClick { get; set; }

    /// <summary>Overrides generated heading IDs for both rendering and navigation. Null preserves the default ID policy.</summary>
    [Parameter] public Func<HeadingBlock, string?>? HeadingIdResolver { get; set; }

    /// <summary>Optionally replaces a text run. Returning null retains normal text and path handling.</summary>
    [Parameter] public Func<MoMarkdownInlineContext, RenderFragment?>? LiteralTextTemplate { get; set; }

    /// <summary>Optionally replaces inline code. Returning null retains normal code and copy handling.</summary>
    [Parameter] public Func<MoMarkdownInlineContext, RenderFragment?>? InlineCodeTemplate { get; set; }

    private Func<HeadingBlock, string?>? _resolver;
    private readonly Dictionary<HeadingBlock, string?> _resolvedIds = [];
    private (int Start, string? Id)[] _sections = [];

    private MoMarkdownStyling EffectiveStyling => Styling ?? DEFAULT_STYLING;

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        var pipeline = MarkdownPipeline ?? (DisableHtml ? DEFAULT_PIPELINE : TRUSTED_PIPELINE);
        if (_document is null || _parsedPipeline != pipeline || _parsedValue != Value)
        {
            _document = Markdig.Markdown.Parse(Value ?? string.Empty, pipeline);
            _parsedPipeline = pipeline;
            _parsedValue = Value;
        }
        else if (_resolver == HeadingIdResolver) return;

        _resolver = HeadingIdResolver;
        _resolvedIds.Clear();
        var headings = MoMarkdownHeadingParser.ExtractHeadings(_document, heading =>
            _resolvedIds[heading] = _resolver is null ? MoMarkdownHeadingParser.BuildHeadingId(heading) : _resolver(heading),
            _resolver is not null);
        _sections = _resolvedIds.Select(pair => (pair.Key.Span.Start, pair.Value)).ToArray();
        if (!_headings.SequenceEqual(headings))
        {
            _headings = headings;
            await HeadingsChanged.InvokeAsync(headings);
        }
    }

    private static MarkdownPipeline CreatePipeline(bool disableHtml)
    {
        var builder = new MarkdownPipelineBuilder().UseAdvancedExtensions();
        // Keep authored identifiers separate from the IDs computed for document navigation.
        builder.Extensions.TryRemove<AutoIdentifierExtension>();
        if (disableHtml) builder.DisableHtml();
        return builder.Build();
    }

    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (_document is not null)
            RenderMarkdownRoot(builder, _document);
    }

    /// <summary>Renders the document root. Derived renderers can initialize traversal-specific state here.</summary>
    protected virtual void RenderMarkdownRoot(RenderTreeBuilder builder, ContainerBlock container)
    {
        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "class", "mo-markdown-body");
        builder.OpenRegion(2);
        RenderChildBlocks(builder, container, Props?.Body.OverrideTypo ?? Typo.body1);
        builder.CloseRegion();
        builder.CloseElement();
    }

    /// <summary>Traverses children of the root, a quote, a list item, or an extension container without modifying the AST.</summary>
    protected virtual void RenderChildBlocks(RenderTreeBuilder builder, ContainerBlock container, Typo bodyTypo)
    {
        foreach (var block in container)
            RenderBlock(builder, block, bodyTypo);
    }

    /// <summary>Renders one parsed block using the shared Markdown dispatch.</summary>
    protected void RenderBlock(RenderTreeBuilder builder, Block block, Typo bodyTypo)
    {
        builder.OpenRegion(0);
        switch (block)
        {
            case HeadingBlock heading:
                var typo = (Typo)heading.Level;
                RenderTextBlock(builder, heading, $"h{heading.Level}",
                    Props?.Heading.OverrideTypo?.Invoke(typo) ?? typo, _resolvedIds.GetValueOrDefault(heading));
                break;
            case ParagraphBlock paragraph:
                RenderTextBlock(builder, paragraph, "p", bodyTypo);
                break;
            case QuoteBlock quote:
                builder.OpenElement(0, "blockquote");
                builder.OpenRegion(1);
                RenderChildBlocks(builder, quote, bodyTypo);
                builder.CloseRegion();
                builder.CloseElement();
                break;
            case ListBlock list:
                RenderList(builder, list, bodyTypo);
                break;
            case Table table:
                RenderTable(builder, table, bodyTypo);
                break;
            case ThematicBreakBlock:
                builder.OpenComponent<MudDivider>(0);
                builder.CloseComponent();
                break;
            case CodeBlock code:
                RenderCodeBlock(builder, code, (code as FencedCodeBlock)?.Info);
                break;
            case HtmlBlock html:
                RenderHtmlBlock(builder, html);
                break;
            case LinkReferenceDefinitionGroup:
            case LinkReferenceDefinition:
                break;
            case ContainerBlock container:
                RenderChildBlocks(builder, container, bodyTypo);
                break;
            case LeafBlock leaf when leaf.Inline is not null:
                RenderTextBlock(builder, leaf, "p", bodyTypo);
                break;
            case LeafBlock leaf:
                builder.AddContent(0, leaf.Lines.ToString());
                break;
        }
        builder.CloseRegion();
    }

    private void RenderTextBlock(RenderTreeBuilder builder, LeafBlock block, string tag, Typo typo, string? id = null)
    {
        builder.OpenElement(0, tag);
        builder.AddAttribute(1, "id", id);
        builder.AddAttribute(2, "class", $"mud-typography mud-typography-{typo}");
        if (block.Inline is not null)
        {
            builder.OpenRegion(3);
            RenderInlines(builder, block.Inline);
            builder.CloseRegion();
        }
        builder.CloseElement();
    }

    private void RenderList(RenderTreeBuilder builder, ListBlock list, Typo bodyTypo)
    {
        builder.OpenElement(0, list.IsOrdered ? "ol" : "ul");
        if (list.IsOrdered && int.TryParse(list.OrderedStart, CultureInfo.InvariantCulture, out var start) && start != 1)
            builder.AddAttribute(1, "start", start);

        foreach (ListItemBlock item in list)
        {
            builder.OpenElement(2, "li");
            builder.OpenRegion(3);
            RenderChildBlocks(builder, item, bodyTypo);
            builder.CloseRegion();
            builder.CloseElement();
        }
        builder.CloseElement();
    }

    private void RenderTable(RenderTreeBuilder builder, Table table, Typo bodyTypo)
    {
        var styling = EffectiveStyling.Table;
        builder.OpenComponent<MudSimpleTable>(0);
        builder.AddComponentParameter(1, nameof(MudSimpleTable.Striped), styling.IsStriped);
        builder.AddComponentParameter(2, nameof(MudSimpleTable.Bordered), styling.IsBordered);
        builder.AddComponentParameter(3, nameof(MudSimpleTable.Elevation), styling.Elevation);
        builder.AddComponentParameter(4, nameof(MudSimpleTable.Dense), styling.Dense);
        builder.AddComponentParameter(5, nameof(MudSimpleTable.ChildContent), (RenderFragment)(content =>
        {
            if (table.Count > 0 && table[0] is TableRow { IsHeader: true })
            {
                content.OpenElement(0, "thead");
                foreach (TableRow row in table)
                {
                    if (!row.IsHeader) break;
                    RenderTableRow(content, table, row, bodyTypo);
                }
                content.CloseElement();
            }

            content.OpenElement(1, "tbody");
            foreach (TableRow row in table)
            {
                if (!row.IsHeader)
                    RenderTableRow(content, table, row, bodyTypo);
            }
            content.CloseElement();
        }));
        builder.CloseComponent();
    }

    private void RenderTableRow(RenderTreeBuilder builder, Table table, TableRow row, Typo bodyTypo)
    {
        builder.OpenRegion(0);
        builder.OpenElement(0, "tr");
        for (var index = 0; index < row.Count; index++)
        {
            var cell = (TableCell)row[index];
            var column = cell.ColumnIndex >= 0 ? cell.ColumnIndex : index;
            var alignment = column < table.ColumnDefinitions.Count ? table.ColumnDefinitions[column].Alignment : null;
            var style = alignment is { } align ? $"text-align: {align.ToString().ToLowerInvariant()};" : string.Empty;
            if (EffectiveStyling.Table.CellMinWidth is >= 0 and var width)
                style += $"min-width: {width.ToString(CultureInfo.InvariantCulture)}px;";

            builder.OpenElement(1, row.IsHeader ? "th" : "td");
            if (style.Length != 0) builder.AddAttribute(2, "style", style);
            if (cell.ColumnSpan > 1) builder.AddAttribute(3, "colspan", cell.ColumnSpan);
            if (cell.RowSpan > 1) builder.AddAttribute(4, "rowspan", cell.RowSpan);
            builder.OpenRegion(5);
            foreach (var block in cell)
                RenderBlock(builder, block, bodyTypo);
            builder.CloseRegion();
            builder.CloseElement();
        }
        builder.CloseElement();
        builder.CloseRegion();
    }

    private void RenderCodeBlock(RenderTreeBuilder builder, CodeBlock code, string? info)
    {
        var text = code.Lines.ToString();
        if (EnableMermaid && string.Equals(info?.Trim(), "mermaid-tabs", StringComparison.OrdinalIgnoreCase))
        {
            builder.OpenComponent<MoMarkdownMermaidViews>(0);
            builder.AddComponentParameter(1, nameof(MoMarkdownMermaidViews.Definition), text);
            builder.AddComponentParameter(2, nameof(MoMarkdownMermaidViews.Nodes), MermaidNodes);
            builder.AddComponentParameter(3, nameof(MoMarkdownMermaidViews.NodeActivated), MermaidNodeActivated);
            builder.AddComponentParameter(4, nameof(MoMarkdownMermaidViews.MarkdownPipeline), _parsedPipeline);
            builder.AddComponentParameter(5, nameof(MoMarkdownMermaidViews.DisableHtml), DisableHtml);
            builder.AddComponentParameter(6, nameof(MoMarkdownMermaidViews.Props), Props);
            builder.AddComponentParameter(7, nameof(MoMarkdownMermaidViews.Styling), Styling);
            builder.AddComponentParameter(8, nameof(MoMarkdownMermaidViews.LinkTemplate), LinkTemplate);
            builder.AddComponentParameter(9, nameof(MoMarkdownMermaidViews.OnLinkClick), OnLinkClick);
            builder.AddComponentParameter(10, nameof(MoMarkdownMermaidViews.EnableCodeCopy), EnableCodeCopy);
            builder.AddComponentParameter(11, nameof(MoMarkdownMermaidViews.FrameReader), FrameMermaidReader);
            builder.CloseComponent();
            return;
        }

        if (EnableMermaid && string.Equals(info?.Trim(), "mermaid", StringComparison.OrdinalIgnoreCase))
        {
            builder.OpenComponent<MoMarkdownMermaidBlock>(12);
            builder.AddComponentParameter(13, nameof(MoMarkdownMermaidBlock.Definition), text);
            builder.AddComponentParameter(14, nameof(MoMarkdownMermaidBlock.Nodes), MermaidNodes);
            builder.AddComponentParameter(15, nameof(MoMarkdownMermaidBlock.NodeActivated), MermaidNodeActivated);
            builder.AddComponentParameter(16, nameof(MoMarkdownMermaidBlock.FrameReader), FrameMermaidReader);
            builder.CloseComponent();
            return;
        }

        var hasFenceCommand = code is FencedCodeBlock && !string.IsNullOrWhiteSpace(FencedCodeCopyLabel);
        if (hasFenceCommand)
        {
            builder.OpenElement(17, "figure");
            builder.AddAttribute(18, "class", "mo-markdown-fence");
            builder.OpenElement(19, "figcaption");
            builder.AddAttribute(20, "class", "mo-markdown-fence-heading");
            builder.AddAttribute(21, "data-markdown-search-ignore", "true");
            builder.OpenElement(22, "span");
            builder.AddContent(23, info);
            builder.CloseElement();
            builder.OpenComponent<MoCopyButton>(24);
            builder.AddComponentParameter(25, nameof(MoCopyButton.Value), text);
            builder.AddComponentParameter(26, nameof(MoCopyButton.Label), FencedCodeCopyLabel);
            builder.AddComponentParameter(27, nameof(MoCopyButton.AsCommand), true);
            builder.AddComponentParameter(28, nameof(MoCopyButton.CommandVariant), Variant.Text);
            builder.CloseComponent();
            builder.CloseElement();
        }

        builder.OpenComponent<MoMarkdownCodeBlock>(29);
        builder.AddComponentParameter(30, nameof(MoMarkdownCodeBlock.Text), text);
        builder.AddComponentParameter(31, nameof(MoMarkdownCodeBlock.Language), info);
        builder.AddComponentParameter(32, nameof(MoMarkdownCodeBlock.ShowCopyButton), !hasFenceCommand && EffectiveStyling.CodeBlock.CopyButton);
        builder.AddComponentParameter(33, nameof(MoMarkdownCodeBlock.CopyButtonText), EffectiveStyling.CodeBlock.CopyButtonText);
        builder.CloseComponent();

        if (hasFenceCommand) builder.CloseElement();
    }

    private void RenderHtmlBlock(RenderTreeBuilder builder, HtmlBlock block)
    {
        var html = block.Lines.ToString();
        if (DisableHtml)
        {
            builder.AddContent(0, html);
        }
        else if (MoMarkdownHtml.TryGetDetails(html, out var content, out var open))
        {
            builder.OpenElement(1, "details");
            builder.AddAttribute(2, "class", "mo-markdown-details");
            builder.AddAttribute(3, "open", open);
            builder.AddMarkupContent(4, content);
            builder.CloseElement();
        }
        else
        {
            builder.AddMarkupContent(5, html);
        }
    }

    private void RenderInlines(RenderTreeBuilder builder, ContainerInline container, bool inLink = false)
    {
        for (var inline = container.FirstChild; inline is not null; inline = inline.NextSibling)
        {
            builder.OpenRegion(0);
            // Blazor parses markup frames independently. Keep balanced raw tags and their contents in one frame.
            if (!DisableHtml && inline is HtmlInline html && MoMarkdownHtml.FindSpanEnd(html) is { } end)
            {
                builder.AddMarkupContent(0, MoMarkdownHtml.RenderSpan(html, end, _parsedPipeline!, ResolveLinkUrl, ResolveAutolinkUrl));
                inline = end;
            }
            else
            {
                builder.OpenRegion(1);
                RenderInline(builder, inline, inLink);
                builder.CloseRegion();
            }
            builder.CloseRegion();
        }
    }

    private void RenderInline(RenderTreeBuilder builder, Inline inline, bool inLink)
    {
        switch (inline)
        {
            case LinkInline link:
                RenderLink(builder, link);
                break;
            case AutolinkInline auto:
                RenderAnchor(builder, ResolveAutolinkUrl(auto), null, label => label.AddContent(0, auto.Url));
                break;
            case EmphasisInline emphasis:
                var tag = (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
                {
                    ('*' or '_', 2) => "strong",
                    ('*' or '_', 1) => "em",
                    ('~', 2) => "del",
                    ('~', 1) => "sub",
                    ('^', 1) => "sup",
                    ('+', 2) => "ins",
                    ('=', 2) => "mark",
                    _ => "span"
                };
                builder.OpenElement(0, tag);
                builder.OpenRegion(1);
                RenderInlines(builder, emphasis, inLink);
                builder.CloseRegion();
                builder.CloseElement();
                break;
            case CodeInline code:
                if (InlineCodeTemplate?.Invoke(Context(code, code.Content, inLink)) is { } customCode)
                    builder.AddContent(0, customCode);
                else if (EnableCodeCopy && !inLink && MoMarkdownCodePaths.IsFilePath(code.Content))
                    RenderCopyableCode(builder, code.Content);
                else
                {
                    builder.OpenElement(0, "code");
                    builder.AddContent(1, code.Content);
                    builder.CloseElement();
                }
                break;
            case LiteralInline literal:
                var text = literal.Content.ToString();
                if (LiteralTextTemplate?.Invoke(Context(literal, text, inLink)) is { } customText)
                    builder.AddContent(0, customText);
                else if (EnableCodeCopy && !inLink && MoMarkdownCodePaths.CreateContent(text) is { } copyable)
                    builder.AddContent(0, copyable);
                else
                    builder.AddContent(1, text);
                break;
            case LineBreakInline { IsHard: true }:
                builder.OpenElement(0, "br");
                builder.CloseElement();
                break;
            case LineBreakInline:
                builder.AddContent(0, " ");
                break;
            case HtmlEntityInline entity:
                builder.AddContent(0, entity.Transcoded.ToString());
                break;
            case TaskList task:
                builder.OpenElement(0, "input");
                builder.AddAttribute(1, "type", "checkbox");
                builder.AddAttribute(2, "disabled", true);
                builder.AddAttribute(3, "checked", task.Checked);
                builder.CloseElement();
                break;
            case HtmlInline html:
                if (DisableHtml) builder.AddContent(0, html.Tag);
                else builder.AddMarkupContent(1, html.Tag);
                break;
            case FootnoteLink { IsBackLink: false } note:
                builder.OpenElement(0, "sup");
                builder.AddContent(1, $"[{note.Footnote.Order}]");
                builder.CloseElement();
                break;
            case FootnoteLink:
                break;
            case ContainerInline nested:
                RenderInlines(builder, nested, inLink);
                break;
            default:
                if (_parsedValue is { } source && inline.Span.Start >= 0 && inline.Span.End < source.Length && inline.Span.End >= inline.Span.Start)
                    builder.AddContent(0, source[inline.Span.Start..(inline.Span.End + 1)]);
                break;
        }
    }

    internal static void RenderCopyableCode(RenderTreeBuilder builder, string text)
    {
        builder.OpenComponent<MoMarkdownInlineCode>(0);
        builder.AddComponentParameter(1, nameof(MoMarkdownInlineCode.Text), text);
        builder.CloseComponent();
    }

    private MoMarkdownInlineContext Context(Inline inline, string text, bool inLink)
    {
        var parent = inline.Parent;
        while (parent?.Parent is { } ancestor) parent = ancestor;
        var start = inline.Span.Start;
        var section = Array.FindLastIndex(_sections, item => item.Start <= start);
        return new(text, start, inline.Span.End, parent?.ParentBlock is HeadingBlock, inLink,
            section < 0 ? null : _sections[section].Id);
    }

    private void RenderLink(RenderTreeBuilder builder, LinkInline link)
    {
        RenderFragment label = content => RenderInlines(content, link, inLink: true);
        if (!link.IsImage && LinkTemplate?.Invoke(new MoMarkdownLink(link.Url, link.Title, label)) is { } template)
        {
            builder.AddContent(0, template);
            return;
        }

        var url = ResolveLinkUrl(link);
        if (link.IsImage)
        {
            var alt = MoMarkdownHtml.GetPlainText(link);
            if (url is null)
            {
                builder.AddContent(1, alt);
                return;
            }

            builder.OpenElement(2, "img");
            builder.AddAttribute(3, "src", url);
            builder.AddAttribute(4, "alt", alt);
            builder.AddAttribute(5, "title", link.Title);
            builder.CloseElement();
            return;
        }

        builder.OpenRegion(6);
        RenderAnchor(builder, url, link.Title, label);
        builder.CloseRegion();
    }

    private void RenderAnchor(RenderTreeBuilder builder, string? url, string? title, RenderFragment label)
    {
        if (url is null)
        {
            builder.AddContent(0, label);
            return;
        }

        var underline = EffectiveStyling.Link.Underline;
        if (OnLinkClick.HasDelegate)
        {
            builder.OpenElement(1, "a");
            builder.AddAttribute(2, "href", url);
            builder.AddAttribute(3, "class", $"mud-typography mud-link mud-link-underline-{underline.ToString().ToLowerInvariant()}");
            builder.AddAttribute(4, "title", title);
            builder.AddEventPreventDefaultAttribute(5, "onclick", true);
            builder.AddAttribute(6, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () => OnLinkClick.InvokeAsync(url)));
            builder.AddContent(7, label);
            builder.CloseElement();
            return;
        }

        var external = Props?.Link.DisableTargetBlank != true && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https";
        builder.OpenComponent<MudLink>(8);
        builder.AddComponentParameter(9, nameof(MudLink.Href), url);
        builder.AddComponentParameter(10, nameof(MudLink.Target), external ? "_blank" : null);
        builder.AddComponentParameter(11, nameof(MudLink.Underline), underline);
        builder.AddAttribute(12, "rel", external ? "noopener noreferrer" : null);
        builder.AddAttribute(13, "title", title);
        builder.AddComponentParameter(14, nameof(MudLink.ChildContent), label);
        builder.CloseComponent();
    }

    private string? ResolveLinkUrl(LinkInline link)
    {
        var url = Props?.Link.OverrideUrl is { } resolve ? resolve(link) : link.GetDynamicUrl?.Invoke() ?? link.Url;
        return MoMarkdownHtml.IsSafeUrl(url, DisableHtml) ? url : null;
    }

    private string? ResolveAutolinkUrl(AutolinkInline link)
        => ResolveLinkUrl(new LinkInline { Url = link.IsEmail ? $"mailto:{link.Url}" : link.Url });
}
