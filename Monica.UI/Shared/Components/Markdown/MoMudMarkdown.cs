using System.Text;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Monica.UI.Shared.Components.Visual;
using MudBlazor;

namespace Monica.UI.Shared.Components.Markdown;

/// <summary>
/// Extends <see cref="MudMarkdown"/> with Mermaid diagrams, copyable file paths and selective link templates.
/// </summary>
public class MoMudMarkdown : MudMarkdown
{
    private IReadOnlyList<MoMarkdownHeading> _headings = [];
    private int _tableOfContentsHeadingCount;

    /// <summary>
    /// Gets or sets whether Mermaid fenced code blocks should be rendered as diagrams.
    /// </summary>
    [Parameter]
    public bool EnableMermaid { get; set; } = true;

    /// <summary>Uses the framed treatment for Mermaid previews and their reader.</summary>
    [Parameter] public bool FrameMermaidReader { get; set; }

    /// <summary>Host-owned flowchart aliases, accessible labels and trusted kind icons.</summary>
    [Parameter] public IReadOnlyDictionary<string, MoMermaidNode>? MermaidNodes { get; set; }

    /// <summary>Activates a host-owned diagram node without evaluating authored JavaScript.</summary>
    [Parameter] public EventCallback<string> MermaidNodeActivated { get; set; }

    /// <summary>
    /// Enables click-to-copy for recognizable file paths in prose or inline code. Defaults to true.
    /// Other inline code, including identifiers and commands, keeps standard Markdown rendering.
    /// Code inside links remains part of the link; fenced blocks retain their own copy control.
    /// </summary>
    [Parameter]
    public bool EnableCodeCopy { get; set; } = true;

    /// <summary>Optional localized copy command for the toolbar on ordinary fenced code blocks.</summary>
    [Parameter] public string? FencedCodeCopyLabel { get; set; }

    /// <summary>
    /// Raised when the parsed markdown headings change.
    /// </summary>
    [Parameter]
    public EventCallback<IReadOnlyList<MoMarkdownHeading>> HeadingsChanged { get; set; }

    /// <summary>
    /// Optionally renders selected non-image links before asset URL resolution.
    /// Return null to preserve the default renderer for a link. While <see cref="RestrictLinkTargets"/> is enabled, a link
    /// whose destination is neither a relative reference nor an absolute HTTP(S) URI then keeps only its label.
    /// <see cref="MoMarkdownLink.Url"/> is the unvalidated destination; a template that renders its own link must
    /// check it with <see cref="MoMarkdownLinkTarget.IsAllowed"/> when link targets are restricted.
    /// </summary>
    [Parameter]
    public Func<MoMarkdownLink, RenderFragment?>? LinkTemplate { get; set; }

    /// <summary>
    /// Restricts link destinations to relative references and absolute HTTP(S) URIs. Defaults to <see langword="false"/>,
    /// which renders every destination as a link. While enabled, a link to any other destination keeps only its label text
    /// and produces neither an anchor nor a link command. Enable it for untrusted content such as model output;
    /// <see cref="MoMarkdown"/> derives it from <see cref="MoMarkdown.DisableHtml"/>.
    /// </summary>
    [Parameter]
    public bool RestrictLinkTargets { get; set; }

    public override async Task SetParametersAsync(ParameterView parameters)
    {
        await base.SetParametersAsync(parameters);

        var headings = MoMarkdownHeadingParser.Parse(Value);
        _tableOfContentsHeadingCount = headings.Count(x => x.Level <= 3);

        if (_headings.SequenceEqual(headings))
        {
            return;
        }

        _headings = headings;

        if (HeadingsChanged.HasDelegate)
        {
            await HeadingsChanged.InvokeAsync(_headings);
        }
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        var originalHasTableOfContents = HasTableOfContents;
        HasTableOfContents = HasTableOfContents && _tableOfContentsHeadingCount > 0;

        try
        {
            base.BuildRenderTree(builder);
        }
        finally
        {
            HasTableOfContents = originalHasTableOfContents;
        }
    }

    /// <inheritdoc />
    protected override void RenderInlines(RenderTreeBuilder builder, ref int elementIndex, ContainerInline inlines)
    {
        if (LinkTemplate is not null || RestrictLinkTargets)
        {
            foreach (var link in inlines.OfType<LinkInline>().Where(static link => !link.IsImage).ToArray())
            {
                RenderFragment label = childBuilder =>
                {
                    var childIndex = 0;
                    RenderInlines(childBuilder, ref childIndex, link);
                };
                // A host template owns the destination it renders. Without one, a destination refused while link targets
                // are restricted keeps only its label instead of producing an anchor or a link command.
                var content = LinkTemplate?.Invoke(new MoMarkdownLink(link.Url, link.Title, label))
                              ?? (RestrictLinkTargets && !MoMarkdownLinkTarget.IsAllowed(link.Url) ? label : null);
                if (content is not null)
                {
                    link.ReplaceBy(new TemplatedInline(content), copyChildren: false);
                }
            }
        }

        if (EnableCodeCopy && !IsLinkOrHtmlContent(inlines))
        {
            foreach (var inline in inlines.ToArray())
            {
                RenderFragment? content = inline switch
                {
                    CodeInline code when MoMarkdownCodePaths.IsFilePath(code.Content)
                        => builder => RenderCopyableCode(builder, code.Content),
                    LiteralInline literal => MoMarkdownCodePaths.CreateContent(literal.Content.ToString()),
                    _ => null
                };
                if (content is not null)
                {
                    inline.ReplaceBy(new TemplatedInline(content), copyChildren: false);
                }
            }
        }

        base.RenderInlines(builder, ref elementIndex, inlines);
    }

    /// <inheritdoc />
    protected override void OnRenderInlinesDefault(RenderTreeBuilder builder, ref int elementIndex, Inline inline)
    {
        if (inline is TemplatedInline templated)
        {
            builder.AddContent(0, templated.Content);
            elementIndex++;
            return;
        }

        base.OnRenderInlinesDefault(builder, ref elementIndex, inline);
    }

    private static bool IsLinkOrHtmlContent(ContainerInline inlines)
    {
        for (var container = inlines; container is not null; container = container.Parent)
        {
            if (container is LinkInline || container.Any(static inline => inline is HtmlInline))
            {
                return true;
            }
        }

        return false;
    }

    internal static void RenderCopyableCode(RenderTreeBuilder builder, string text)
    {
        builder.OpenComponent<MoMarkdownInlineCode>(0);
        builder.AddComponentParameter(1, nameof(MoMarkdownInlineCode.Text), text);
        builder.CloseComponent();
    }

    private sealed class TemplatedInline(RenderFragment content) : Inline
    {
        public RenderFragment Content { get; } = content;
    }

    /// <inheritdoc />
    protected override void RenderCodeBlock(in RenderTreeBuilder builder, ref int elementIndex, in CodeBlock code, in string? info, Typo typo)
    {
        if (EnableMermaid && string.Equals(info?.Trim(), "mermaid-tabs", StringComparison.OrdinalIgnoreCase))
        {
            builder.OpenComponent<MoMarkdownMermaidViews>(0);
            builder.AddComponentParameter(1, nameof(MoMarkdownMermaidViews.Definition), CreateCodeBlockText(code));
            builder.AddComponentParameter(2, nameof(MoMarkdownMermaidViews.Nodes), MermaidNodes);
            builder.AddComponentParameter(3, nameof(MoMarkdownMermaidViews.NodeActivated), MermaidNodeActivated);
            builder.AddComponentParameter(4, nameof(MoMarkdownMermaidViews.MarkdownPipeline), MarkdownPipeline);
            builder.AddComponentParameter(5, nameof(MoMarkdownMermaidViews.Props), Props);
            builder.AddComponentParameter(6, nameof(MoMarkdownMermaidViews.Styling), Styling);
            builder.AddComponentParameter(7, nameof(MoMarkdownMermaidViews.LinkTemplate), LinkTemplate);
            builder.AddComponentParameter(8, nameof(MoMarkdownMermaidViews.EnableCodeCopy), EnableCodeCopy);
            builder.AddComponentParameter(9, nameof(MoMarkdownMermaidViews.FrameReader), FrameMermaidReader);
            builder.AddComponentParameter(10, nameof(MoMarkdownMermaidViews.RestrictLinkTargets), RestrictLinkTargets);
            builder.CloseComponent();
            elementIndex += 2;
            return;
        }

        if (EnableMermaid && string.Equals(info?.Trim(), "mermaid", StringComparison.OrdinalIgnoreCase))
        {
            builder.OpenComponent<MoMarkdownMermaidBlock>(0);
            builder.AddComponentParameter(1, nameof(MoMarkdownMermaidBlock.Definition), CreateCodeBlockText(code));
            builder.AddComponentParameter(2, nameof(MoMarkdownMermaidBlock.Nodes), MermaidNodes);
            builder.AddComponentParameter(3, nameof(MoMarkdownMermaidBlock.NodeActivated), MermaidNodeActivated);
            builder.AddComponentParameter(4, nameof(MoMarkdownMermaidBlock.FrameReader), FrameMermaidReader);
            builder.CloseComponent();
            elementIndex += 2;
            return;
        }

        if (code is FencedCodeBlock && FencedCodeCopyLabel is { } copyLabel && !string.IsNullOrWhiteSpace(copyLabel))
        {
            builder.OpenRegion(0);
            builder.OpenElement(1, "figure");
            builder.AddAttribute(2, "class", "mo-markdown-fence");
            builder.OpenElement(3, "figcaption");
            builder.AddAttribute(4, "class", "mo-markdown-fence-heading");
            builder.OpenElement(5, "span");
            builder.AddContent(6, info);
            builder.CloseElement();
            builder.OpenComponent<MoCopyButton>(7);
            builder.AddComponentParameter(8, nameof(MoCopyButton.Value), CreateCodeBlockText(code));
            builder.AddComponentParameter(9, nameof(MoCopyButton.Label), copyLabel);
            builder.AddComponentParameter(10, nameof(MoCopyButton.AsCommand), true);
            builder.AddComponentParameter(11, nameof(MoCopyButton.CommandVariant), Variant.Text);
            builder.CloseComponent();
            builder.CloseElement();
            var contentIndex = 12;
            base.RenderCodeBlock(builder, ref contentIndex, code, info, typo);
            builder.CloseElement();
            builder.CloseRegion();
            elementIndex += 2;
            return;
        }

        base.RenderCodeBlock(builder, ref elementIndex, code, info, typo);
    }

    private static string CreateCodeBlockText(CodeBlock code)
    {
        if (code.Lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        var isFirstLine = true;

        foreach (var line in code.Lines)
        {
            if (!isFirstLine)
            {
                builder.AppendLine();
            }

            builder.Append(line.ToString());
            isFirstLine = false;
        }

        return builder.ToString();
    }
}
