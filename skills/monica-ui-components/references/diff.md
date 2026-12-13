# Text comparison and embedded Diff viewers

For embedded comparisons, reference `Monica.UI` and call `AddDiffHighlight()` inside `builder.AddMonica(...)`. This registers the service and facade only. It never publishes HTTP routes, even when the host enables minimal APIs globally.

For the `/diff-highlight-debug` workspace, reference `Monica.Utilities.UI` and call `AddDiffHighlightUI()`. It includes the shared module, localization and Shell. Keep the host's `UseMonica()` and `MapMonica()` lifecycle and operational access policy. The workbench follows the host's minimal API policy by default. To enable just its POST endpoints (`/diff-highlight`, `/diff-highlight/statistics`, `/diff-highlight/identical`), use `AddDiffHighlightUI(options => options.EnableMinimalApi = true)`.

The debug workspace opens on the Config JSON specimen with the drafts collapsed. Use `?preset=whitespace` for the whitespace and case specimen, or select a specimen in the workspace. Use **Edit drafts** to modify either input and **Comparison rules** to control normalization and automatic comparison. The page's embedded preview gives the same accepted comparison a 38rem code viewport. The finding and change-block map always describe the complete accepted comparison, including when the reader shows one side.

## Compare through the real service contract

`DiffHighlightFacade.HighlightAsync(original, updated, options)` returns a `Result<DiffHighlightResult>`. Check failure before reading its data. A successful result contains the full line models, side-specific numbers and character ranges, logical statistics, serialized output, options and processing duration. Statistics describe the complete comparison, including when a reader shows only one side.

| Setting | Built-in behavior |
| --- | --- |
| Module defaults | Line mode, HTML output, context request 3, character-detail maximum 1000, both ignore flags false. The debug workspace starts with Character mode. |
| Line | Separate added/deleted lines and matched unchanged lines. |
| Character / Mixed | Both currently use adjacent changed-line pairing with character details when eligible. Mixed does not imply a separate matching strategy. |
| Ignore whitespace | Trims leading and trailing whitespace for line equality; it does not remove or collapse internal whitespace. Returned source text remains raw. |
| Ignore case | Uses invariant case normalization for line equality. Returned text and character-range content remain raw. |
| Character limit | The configured maximum gates line pairing. The selected SimpleMyers algorithm additionally caps matching at 1000 UTF-16 code units per nonempty side. Raising the configured maximum does not lift that fixed cap. Longer changed lines retain line-level added/deleted evidence. |
| ContextLines | Algorithms and service renderers return all lines. The interactive HTML reader uses this value for its own reversible unchanged-line folding. |
| Output | HTML, Markdown source and plain text. Serialized Markdown/plain text are strings, not a request to execute embedded markup. |

Deleted character ranges use UTF-16 positions in the original text; added ranges use positions in the updated text. A final inserted/deleted suffix is part of the returned ranges. Positions do not describe grapheme clusters, and repeated characters can admit more than one valid LCS alignment. Do not assume a particular prefix match when the original string occurs more than once.

The selected algorithm uses quadratic LCS matching. `HighlightAsync` schedules real work without a computation-cancellation contract. Do not advertise a Cancel action or progress percentage. The module's custom-renderer registration is not consumed by the current service renderer factory; do not rely on that option to replace built-in output.

## Embed a computing viewer

Use the normal Monica UI host and register `AddDiffHighlight()`. An owning card, dialog, or drawer supplies the comparison's purpose and uses `Embedded="true"` to render the compact deck:

```razor
@using Monica.UI.UIDiffHighlight.Components
@using Monica.UI.UIDiffHighlight.Models

<DiffViewer OriginText="@original"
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
    private readonly DiffHighlightOptions options = new() { Mode = EDiffHighlightMode.Character };
    private readonly DiffPathTarget[] targets =
    [
        new("BatchSize", "BatchSize", EDiffLineType.Modified, new DiffSourceLines(2, 2), new DiffSourceLines(2, 2))
    ];
}
```

Path targets use one-based inclusive source line intervals in the exact admitted documents. Use null for an absent side and `SelectedPath` to reveal a target from a structured list. Each path jumps into the complete accepted comparison. Callers own document normalization, redaction, and rollback direction. Building ranges before formatting the final strings can target the wrong line, especially for nested properties or escaped names.

The compact deck shares the HTML line renderer with standalone results. Split, Unified, Updated only, and Original only are reader choices. Character and Line in the compact computing viewer request a new comparison through its existing controller. The hunk strip represents contiguous changed lines, and kind toggles emphasize their portions without removing source rows. The reader folds unchanged gaps locally using `ContextLines` and exposes individual expanded gaps. Search accesses the displayed sides and reveals matches inside folded spans. Wrap and whitespace markers preserve the source text, and the copy action exports the accepted comparison. The serialized formats remain encoded literal output with their own copy action.

Embedded Split remains side by side above 620 px of reader width and shows unchanged lines once when stacked. Unified and single-side modes retain their unchanged rows at narrow widths when those rows are outside a folded gap. The embedded code viewport defaults to 26rem and accepts `MaxBodyHeight`. `Flush` lets an enclosing card own the border. Non-embedded readers default to a 38rem bound and stack below 760 px. Standalone results can opt into continuous shell scrolling.

Changed draft text or settings and re-enabling `AutoRefresh` request comparison. With `AutoRefresh = false`, changes mark retained evidence as belonging to earlier supplied inputs; call and await `RefreshDiffAsync()` to compare deliberately. Each request captures text, options and styles by value. Actual work runs serially, with the latest pending draft replacing older pending requests. An obsolete completion cannot replace current evidence. A failed attempt retains the previous whole result and reports the failure separately. Both-empty inputs clear retained evidence without invoking the facade. With embedded chrome the reader shows an explicit both-empty notice.

`ViewMode` defaults to Unified. Changing the parent value resets the reader layout. The result-only `DiffResultPresentation` defaults to neutral localized provenance captions: "Content compared" for current inputs and "Inputs changed — showing the last comparison" for earlier inputs. Optional `CurrentInputsLabel` and `EarlierInputsLabel` parameters supply caller-owned contextual captions without changing currentness or comparison behavior; null preserves those defaults. The standalone workspace supplies its draft captions explicitly.

The debug page uses the result-only reader's `Workbench` presentation for the provenance, change summary, and inline search. When this presentation receives `CompareRequested`, the stale-result action delegates to the owner of the drafts. Selecting a change block, changing the layout or filtering the reader does not run the comparison again.

Disposal stops admission and drains already admitted noncancelable comparison work. The scoped facade remains borrowed. Page-only sample loading, draft editors and compact focus behavior belong to the workspace rather than the shared computing wrapper. The page compares both-empty drafts deliberately and distinguishes that accepted empty pair from an uncomputed state.

For authoring a comparison UI, use the UI development in `$monica-ui-development` and working-interface language in `$monica-ui-development` (`references/monica-workbench-design-language.md`) contracts. Inspect accepted source/options separately from current drafts, and verify complete encoded line text and paired-row geometry in real consumers.
