# Render and publish Markdown documents

Use `MoMarkdown` for embedded Markdown and Mermaid diagrams, or register `AddMarkdown()` and `AddMarkdownUI()` for searchable filesystem document libraries at `/markdown-docs`.

## Register document libraries and Markdown UI

`AddMarkdown()` registers the document catalog, fuzzy search, and `MarkdownFacade`. Add discovery roots with `AddDocumentGroup(key, title, basePath)`, and call `AddMarkdownUI()` for `/markdown-docs` and local image serving (requires a Web host with `app.UseMonica()` and `app.MapMonica()`):

```csharp
builder.AddMonica(monica =>
{
    monica.AddMarkdown()
        .AddDocumentGroup("handbook", "Handbook", "docs/handbook")
        .EnableMultilingualDocuments();
    monica.AddMarkdownUI(options => options.EnableMinimalApi = true);
});
```

- The catalog discovers `.md`/`.markdown`, parses front matter, and excludes common build/tool folders (`AddExcludedFolders` extends; `WithExcludedFolders` replaces). `EnableMultilingualDocuments()` maps top-level supported culture folders (`en-US`, `zh-CN`) as language roots.
- Programmatic callers use `MarkdownFacade` (`GetAllDocumentGroupsAsync`, `GetDocumentTreeAsync`, `GetDocumentContentAsync`, `SearchDocumentsAsync`, `RefreshGroupAsync`, `RefreshAllAsync`), checking `Result` before reading `Data`. Search defaults to fuzzy matching, min length `2`, max `50` results, and `180` preview characters.

## Embed Markdown and inspect diagrams

Enable Markdown on the UI foundation with `monica.AddUI(options => options.EnableMarkdown = true)` (see `$monica-infra-ui`, `references/application-hosting.md`), then render `MoMarkdown`:

````razor
@using Monica.UI.Shared.Components.Markdown

<MoMarkdown Value="@DIAGRAM" />

@code {
    private const string DIAGRAM = """
        ```mermaid
        flowchart LR
            A["Source"] --> B["Transform"] --> C["Delivery"]
        ```
        """;
}
````

- `DisableHtml` defaults to `true`, which treats the source as untrusted: raw HTML renders as text, and a link whose destination is neither a relative reference nor an absolute HTTP(S) URI, such as `mailto:`, keeps only its label text. Set `DisableHtml="false"` only for documents the host authors and controls, as the `/markdown-docs` viewer does for catalog documents; the option is not a sanitizer.
- `MoMudMarkdown` keeps every destination clickable unless `RestrictLinkTargets` is `true`; `MoMarkdown` derives it from `DisableHtml`. A `LinkTemplate` that renders its own link must call `MoMarkdownLinkTarget.IsAllowed` for untrusted content.
- `EnableMermaid` defaults to `true`, using the offline packaged Mermaid runtime (ELK layout for flowcharts) and active Monica theme. Every diagram includes an immersive zoom/pan/fit reader (5%–800%, `F` to fit, `0` to reset, `Escape` to close). Select an unbound flowchart node in the reader to inspect its alias and label.
- The Markdown library sets `FrameMermaidReader` for a labeled inline preview and a centered reader with a grid canvas. The zoom range is normally 15%–800%. The lower bound follows the fitted scale when a large diagram needs more room.
- Use [named diagram views](mermaid-views.md) for tabbed views, synchronized explanations, and legends. Set `Props.Body.OverrideTypo` when overriding body typography.
- Set `FencedCodeCopyLabel` to a localized command label to show the language and copy command above ordinary fenced code. The pane keeps syntax highlighting and scrolls long lines inside the code block. Omit it to use the renderer's default code block presentation.
- With the default Markdown style, set `--mo-markdown-inline-code-foreground` on the code element or a containing surface when matching an editorial colour role. Inline code uses the theme primary colour by default.

### Open application details from flowchart nodes

Pass `MermaidNodes` (`IDictionary<string, MoMermaidNode>`) and `MermaidNodeActivated` (`EventCallback<string>`) to turn bound ASCII flowchart aliases (`[A-Za-z][A-Za-z0-9_]*`) into keyboard-accessible buttons with optional icons and kind tooltips. Resolve the returned alias against your binding map (not the visible label), and keep an adjacent accessible list. Mermaid always runs with `securityLevel: strict`; do not author raw `click` callbacks in Markdown.

## Viewer navigation and panes

`/markdown-docs` uses `MarkdownViewerLocation(group, document, fragment, culture).ToRelativeUri()` for shareable URLs. Relative `.md` links rewrite automatically to the viewer route while keeping document language independent of shell UI culture.

```csharp
using Monica.Markdown.UIMarkdown.Models;

var href = new MarkdownViewerLocation(
    "handbook", "getting-started.md", "installation", "en-US").ToRelativeUri();
```

- The bare route opens the first scanner-ordered document in the first library without a blocking fault. Use `view=atlas` for the library inventory, folders, recent documents, and translation parity across detected languages.
- The URL stores the tree filter in `q`, the section in the fragment (including authored {#id} anchors), and the selected search match in `hit`. Changing document language keeps the logical path and offers translations that exist.
- Rescan failure retains the last accepted catalog. The snapshot time records the last successful catalog read in the current visit.
- A tree read failure keeps articles available from the accepted catalog and puts Retry in the library rail. Path and language-layout faults show the affected paths and offer path copying and a rescan.
- The shell scrolls the article. With at least 560px of viewport height, the library pins at 760px of workspace width and the outline at 1020px when headings exist. Smaller workspaces use temporary drawers.
- When embedding viewer subcomponents directly, keep pane visibility and load/error state page-owned: wire sidebar/search/language/outline toggles on `DocumentViewerToolbar`, pass the full catalog `Document` to `DocumentMetadataPanel` (which renders non-reserved front-matter fields as chips), and keep one visible `DocumentLibrarySwitcher` per composition.

## Local image assets

`EnableLocalImageAssetEndpoint` defaults to `true`, but serving requires Minimal APIs enabled (`ModuleMarkdownUIOption.EnableMinimalApi = true` or host `EnableMinimalApiByDefault = true`).

- Mapped at `/markdown-ui/assets/{groupKey}` (configurable via `AssetEndpointBasePath`), allowing `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.svg`, `.bmp`, `.ico`, and `.avif` with matching image content types.
- Relative image URLs resolve against the document's filesystem path and reject any path escaping the registered group root (404). `OpenImageAsync` decodes authored percent-escapes once after HTTP query binding.
