# Text comparison and embedded Diff viewers

Reference `Monica.UI.Console` and register `monica.AddUIConsole()` inside `builder.AddMonica(...)`. A Console workbench already includes it. The service compares the text supplied by the caller in process. Authorize and redact the source documents before passing them to the comparison. Only the standalone workbench (`$monica-infra-devops` → `references/diff-workbench.md`) requires `DiffHighlight.View`.

## Compare documents

Inject `IDiffHighlight` from `Monica.UI.Diff`. Pass the owning operation's cancellation token to skip obsolete work.

```csharp
var result = await diff.HighlightAsync(before, after, new DiffOptions
{
    Mode = EDiffHighlightMode.Character
}, cancellationToken);

if (result is DiffResult.Completed comparison)
{
    ShowComparison(comparison.Lines, comparison.Statistics);
}
else
{
    ShowSizeLimit();
}
```

`DiffResult.TooLarge` means the pair exceeded 2,000,000 UTF-16 code units, 40,000 logical lines, or the line matching budget. It has no statistics or export. Cancellation throws `OperationCanceledException`. Use `Highlight` for a bounded synchronous call. Share the immutable completed result across readers. Reading `HighlightedContent` first generates and caches the requested HTML, Markdown source or plain text.

| Setting | Built-in behavior |
| --- | --- |
| Defaults | Exact line mode, HTML output, three context lines, inline detail up to 1,000 UTF-16 code units per side. |
| Line | Separate added and deleted lines and unchanged matches. |
| Character / Mixed | Pair replacements within each edit. Long lines or an exhausted detail budget retain complete line evidence. |
| IgnoreWhitespace | Trim leading and trailing whitespace only for line matching. |
| IgnoreCase | Use ordinal case-insensitive line matching. Both sides retain their original text. |
| ContextLines | Control folding in the reader. Statistics and export cover every row. |

Deleted ranges use UTF-16 offsets into the original side and added ranges use the updated side. Matching preserves whole Unicode scalars. Repeated characters may have several equally short alignments.

## Embed a computing viewer

Key the viewer by source identity and redaction state when either can change. Ordinary edits retain the last complete result during recomputation and after failures. A new key retires that reader immediately.

```razor
@using Monica.UI.Diff.Components
@using Monica.UI.Diff

<DiffViewer @key="(originalLabel, updatedLabel)"
            OriginText="@original"
            NewText="@updated"
            Options="@options"
            ViewMode="EDiffViewMode.Split"
            Embedded="true"
            OriginalLabel="@originalLabel"
            UpdatedLabel="@updatedLabel"
            PathTargets="@targets" />

@code {
    private readonly string original = "{\n  \"BatchSize\": 40\n}";
    private readonly string updated = "{\n  \"BatchSize\": 60\n}";
    private readonly string originalLabel = "v4";
    private readonly string updatedLabel = "v5";
    private readonly DiffOptions options = new() { Mode = EDiffHighlightMode.Character };
    private readonly DiffPathTarget[] targets =
    [
        new("BatchSize", "BatchSize", EDiffLineType.Modified, new DiffSourceLines(2, 2), new DiffSourceLines(2, 2))
    ];
}
```

Path targets use one-based inclusive source line intervals in the exact admitted documents. Use null for an absent side and `SelectedPath` to reveal a target from a structured list. Each path jumps into the complete accepted comparison. Callers own document normalization, redaction, and rollback direction. Building ranges before formatting the final strings can target the wrong line, especially for nested properties or escaped names.

`AutoRefresh` defaults to true. With manual comparison, update the inputs and await `RefreshDiffAsync()`. Each visit runs one comparison at a time. Changing the draft cancels stale work and retains only the latest pending request. Emptying both inputs clears earlier results. Dispose the reader with its owning view.

For an existing `DiffResult.Completed`, use `DiffResultPresentation` with `Result`. Its `Workbench` presentation adds provenance, summary and search. `CompareRequested` delegates a refresh to the draft owner. Filtering, folding and changing layout reuse the same comparison. The default layout is Unified. Set `Embedded` for a compact reader or `Flush` when a surrounding card owns the border. `MaxBodyHeight` defaults to 26rem embedded and 38rem otherwise.
