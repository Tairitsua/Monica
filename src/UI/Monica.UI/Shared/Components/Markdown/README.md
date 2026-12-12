# Monica Markdown renderer

`MoMarkdown` is the shared interactive Markdown reader in `Monica.UI`. It uses Markdig to parse Markdown and Monica's native Blazor renderer to preserve links, asset resolution, code copy actions, and Mermaid diagrams. The UI foundation (`AddUI()`) always provides the default asset resolver.

For application integration and the document catalog, see the [Markdown component contract](../../../../../../skills/monica-ui-components/references/markdown.md).

## Components

- `MoMarkdown.razor` owns style selection and document-aware asset URL resolution.
- `MoMarkdownRenderer.cs` owns the cached Markdig document, block and inline rendering, and heading notifications. Its protected child-block traversal hook also supports source-range wrappers in the RAG reader.
- `MoMarkdownProps` configures links and heading/body typography; `MoMarkdownStyling` controls table presentation, link underlines, and code copy commands.
- `MoMarkdownCodeBlock.razor` and `MoCodeSyntaxHighlighter.cs` render semantic syntax tokens directly from the source text. Unsupported languages remain plain text.
- `MoMarkdownInlineCode.razor` makes recognizable file paths copyable without modifying link labels or raw HTML spans.
- `MoMarkdownMermaidBlock.razor` and `MoMarkdownMermaidViews.razor` render single and named diagram views using the packaged offline Mermaid runtime.

## Embed Markdown

```razor
@using Monica.UI.Shared.Components.Markdown
@using MudBlazor
@inject NavigationManager Navigation

<MoMarkdown Value="@content" Styling="@_styling" OnLinkClick="OpenLink" />

@code {
    private readonly MoMarkdownStyling _styling = new()
    {
        Table = { Dense = true, IsStriped = true, CellMinWidth = 120 },
        Link = { Underline = Underline.Hover },
        CodeBlock = { CopyButton = true, CopyButtonText = "Copy code" }
    };

    private void OpenLink(string resolvedUrl) => Navigation.NavigateTo(resolvedUrl);
}
```

Omit `OnLinkClick` for normal browser navigation. A custom `LinkTemplate` owns destination validation before asset URL resolution. By default, raw HTML appears as text and resolved Markdown URLs are limited to relative references and HTTP(S). Set `DisableHtml="false"` only for trusted documents. When overriding the parser pipeline, disable automatic heading identifiers if authored aliases must remain distinguishable, and disable HTML parsing for untrusted input.

For ordinary fenced code, optionally pass a localized `FencedCodeCopyLabel` to render the language and copy action in the figure's header. It replaces the block's default copy action; both copy the original code text. Mermaid fences retain their diagram-specific controls.

## Style ownership

The shared entry point `wwwroot/css/mo-theme-main.css` imports the Markdown stylesheets. The default host already loads it; a custom document root must include the same shared assets.

| File | Responsibility |
| --- | --- |
| `MoMarkdown.razor.css` | Scoped host containment |
| `wwwroot/css/markdown/mo-markdown-default.css` | Shared native Markdown structure and default prose style |
| `wwwroot/css/markdown/mo-markdown-code.css` | Code block geometry, copy actions, semantic syntax colors and fenced figures |
| `wwwroot/css/markdown/mo-markdown-hermes-teal.css`, `mo-markdown-vibe-usage-matrix.css` | Current theme-specific Markdown overrides |
| `MoMarkdownMermaidBlock.razor.css`, `MoMarkdownMermaidViews.razor.css` | Diagram presentation |
| `wwwroot/js/mo-markdown-mermaid.js` | Theme-dependent SVG diagram rendering and reader interaction |

Both normal and chunk Markdown rendering share the native body structure so component-specific styling should not reconstruct it. Use the MudBlazor theme palette and Monica typography roles. The syntax color contract is `--mo-code-text`, `--mo-code-background`, `--mo-code-keyword`, `--mo-code-type`, `--mo-code-function`, `--mo-code-number`, `--mo-code-string`, `--mo-code-comment`, and `--mo-code-meta`. Custom themes receive adaptive defaults and can override these tokens under both `:root[data-theme="<token>-<mode>"]` and `.mo-theme-<token>-<mode>` to cover portaled dialogs.

### Prose styles and theme overrides

`StyleKey` selects a Markdown presentation style independently of the active application theme. The default host class is `.mo-markdown-style-default`. Define another style in a packaged stylesheet and import it from `mo-theme-main.css` before using `StyleKey="editorial"`.

```css
.mo-markdown-style-editorial .mo-markdown-body {
    max-width: 72ch;
    margin-inline: auto;
    font-size: 1rem;
    line-height: 1.9;
}

.mo-markdown-style-editorial .mo-markdown-body blockquote {
    border-inline-start-color: var(--mud-palette-primary);
}

:root[data-theme="hermes-teal-light"] .mo-markdown-style-editorial,
:root[data-theme="hermes-teal-dark"] .mo-markdown-style-editorial,
.mo-theme-hermes-teal-light .mo-markdown-style-editorial,
.mo-theme-hermes-teal-dark .mo-markdown-style-editorial {
    --mo-markdown-accent: var(--mud-palette-primary);
}
```

For a page-local override, wrap the component in a native element and use CSS isolation's `::deep` to cross the component boundary:

```razor
<div class="article-preview">
    <MoMarkdown Value="@content" />
</div>
```

```css
.article-preview ::deep .mo-markdown-body {
    max-width: 78ch;
    margin-inline: auto;
}

.article-preview ::deep .mo-markdown-body h1 {
    font-size: 2.4rem;
}
```

Use these stable selectors when customizing native Markdown:

- `.mo-markdown-body`, including `h1` through `h6`, `p`, `ul`, `ol`, `blockquote`, `img`, and `table`.
- `.mo-markdown-body :not(pre) > code` for inline code.
- `.mo-markdown-code-block` and `code.mo-code-block-code` for fenced or indented code.
- `.mo-code-tok--keyword` and its semantic counterparts for syntax colors.
- `.mo-markdown-fence`, `.mo-markdown-details`, and `.mo-markdown-mermaid-surface` for specialized block presentation.
