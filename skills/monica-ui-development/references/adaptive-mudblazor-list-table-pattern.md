# Adaptive MudBlazor List/Table Pattern

Use this pattern when a Monica `MudTable` or `MudDataGrid` has long values (keys, IDs, cron expressions, timestamps) that crowd operational columns, overlap neighbors, or force unnecessary initial horizontal scrollbars. For ordinary card/field overflow, prefer a lightweight scoped wrapper (`min-width: 0; max-width: 100%; overflow-wrap: anywhere; word-break: break-word;`) with a full-value tooltip.

For full page redesigns, consult the [working-interface language](monica-workbench-design-language.md) first to decide between a compact column table and readable multi-line evidence rows.

## Non-Negotiable Rules

1. **No hard-coded substring truncation** (`InstanceId[..8] + "..."`) for layout—render full values and clip with CSS ellipsis.
2. **Always provide full-value access:** `MudTooltip` for short values or a named, keyboard-accessible inspector for long technical identities, preserving exact values in search/data contracts.
3. **Scoped `.razor.css` only**—no broad global CSS, decorative styling, or unrequested shared copy components; keep visuals theme-first with `var(--mud-palette-*)`.
4. **Verify in a real browser**—builds do not catch column collapse, baseline drift, or empty-row alignment.

## Scroll only when the content requires it

Never give a table an unconditional `min-width` or fixed wide column contract. First fit real headers, values, and native sort/filter/action controls with natural or fractional tracks, wrapping, shrinkable owners, or responsive rows; enable local `overflow-x: auto` only when useful content genuinely cannot fit.

- **Empty and no-match states:** Never inherit a populated table's wide `min-width` on empty or zero-match results. With `table-layout: fixed`, MudBlazor v9's native `NoRecordsContent` renders a `<th colspan="1000">` that can collapse real header columns (and mixed `%` + `calc()` `colgroup` widths can collapse empty-state columns even when populated rows look fine). Prefer a padded, component-owned empty/no-match branch outside the table (preserving toolbar, search, counts, and localized empty vs no-match messaging), or reset populated-only min-widths and inspect every visible heading's allocated width.
- **Single scroll owner per direction:** Never nest a second scrolling wrapper around `.mud-table-container` along the same axis. A dialog may own vertical scroll while a genuinely wide table owns horizontal scroll.
- **Protect short operational values inside their rendered owner:** Native table sizing can assign a long identity most of the width while a nested status pill with its own wrapping rule still breaks a short word. Measure populated rows with long identifiers and localized actions. Give status pills, numeric readings and actions single-line content and let the identity column absorb the remaining width. Preserve the exact identity via the row inspector or link.
- **Native pager reflow:** Treat the pager as part of the width contract—inside a narrow dialog even at desktop width, allow toolbar height to grow and reset native margins with matching specificity so rows-per-page, range, and arrows never clip or overlap the final row.
- **Measure real geometry:** Check `clientWidth`/`scrollWidth`, `clientHeight`/`scrollHeight`, and visible scrollbars across empty, sparse, and populated states at phone, intermediate, and desktop widths (including every dialog tab, final row, pager, and post-sort/filter focus). Fix geometry instead of hiding scrollbars with `overflow: hidden`.

## Preserve selection across refreshed objects

When a grid receives recreated DTOs, configure its public `Comparer` on stable item identity and initialize the selected-row set with the same comparer. MudBlazor v9 prunes stale selections during `Items` adoption and can fire `SelectedItemsChanged` without user input; reference equality silently drops logical rows on refresh. Reconcile incoming selection against current identities and project current row objects while preserving explicit Clear, missing-item pruning, and context resets (never blindly ignore empty callbacks or keep a second selection cache).

## Verify the actual responsive threshold

Inspect installed MudBlazor source (`MudTableBase.cs`, `_table.scss`, `_variables.scss`) before pairing local CSS with `Breakpoint`: in v9.11.0, `Breakpoint.Xs` (`mud-xs-table`) stacks at `max-width: 600px` and `Breakpoint.Sm` (`mud-sm-table`) stacks at `960px`. Verify immediately above, at, and below the actual threshold (e.g., 959/960/961px for `Sm`) in both Sidebar and Topbar shell layouts.

- **Protect generated `DataLabel` pseudo-elements:** A cell's `overflow-wrap: anywhere` is inherited by its `::before` `DataLabel` and can split short words mid-character. Give the stacked pseudo-label normal word wrapping and natural minimum size while keeping values shrinkable.
- **Reset desktop column contracts at the stacked breakpoint:** Changing `td` to flex/grid does not cancel a desktop `colgroup`, `table-layout: fixed`, or class-specific `width: 37%`. At the exact native breakpoint, clear desktop widths with matching specificity (for block reflow: hide `colgroup`, make table/`tbody`/`tr` block, set stacked cells to `width: 100%`) and retain visible group labels when headers hide. Note native stacking hides the header `tr` while `thead` may stay `display: table-header-group` at zero height—verify visible painted rows.
- **Narrow dialogs & opaque machine keys:** Native XS flex rows can still widen a narrow dialog when `DataLabel` width, padding, and action minimum widths exceed available width—stack label over value locally, let values/actions wrap, and check scroll position after focusing the last action. Bound noisy machine-key previews with CSS while keeping full searchable values and exact inspector display.

## MudTable CSS-Grid Layout

Wrap the table in a scoped container owning the column contract (note: CSS-grid `display: contents` can conflict with `FixedHeader="true"` sticky positioning—verify before combining):

```razor
<div class="job-definitions-table-wrapper">
    <MudTable Items="@_definitions" Class="job-definitions-table">...</MudTable>
</div>
```

```css
.job-definitions-table-wrapper {
    --table-columns: minmax(12rem, 1.2fr) minmax(14rem, 1.4fr) minmax(12rem, 1fr) minmax(9rem, auto) minmax(11rem, auto);
    overflow-x: auto;
}
.job-definitions-table-wrapper ::deep .mud-table-root {
    display: grid;
    grid-template-columns: var(--table-columns);
    min-width: 0;
}
.job-definitions-table-wrapper ::deep thead,
.job-definitions-table-wrapper ::deep tbody,
.job-definitions-table-wrapper ::deep tr {
    display: contents;
}
.job-definitions-table-wrapper ::deep th,
.job-definitions-table-wrapper ::deep td {
    display: flex;
    align-items: center;
    min-width: 0;
    overflow: hidden;
}
```

- Assign flexible `minmax(..., fr)` tracks to long text columns and fixed/auto minimums to operational columns (cron, timestamps, status, full action buttons). Use `MaxWidth="MaxWidth.False"` on dense pages when container width is the real bottleneck.
- Because `display: contents` removes the row box, apply hover/selected backgrounds to cells (`tr:hover td`) and explicitly span empty rows across all grid columns:

```css
.job-definitions-table-wrapper ::deep tr:has(.mud-table-empty-row) { display: contents; }
.job-definitions-table-wrapper ::deep .mud-table-empty-row {
    grid-column: 1 / -1;
    width: 100%;
    justify-content: center;
    text-align: center;
}
```

### Ellipsis Value Wrappers & Alignment

Put `min-width: 0` on both the flex cell and a block-level inner value wrapper (inline elements ignore container width; verify `MudTooltip` wrappers in DOM):

```css
.job-definitions-table__ellipsis {
    display: block;
    min-width: 0;
    max-width: 100%;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}
```

- For `MudDataGrid`, add `HeaderClass`/`CellClass` and inspect runtime DOM before targeting wrappers via scoped `::deep`.
- Keep cells vertically centered (`align-items: center`), scope badge/button micro-nudges via `:has(...)` or inner wrappers so plain `-` values stay aligned, and verify filter/sort dropdown selected values remain legible at the narrowest owner in every theme.

## Verification Checklist

1. Build with zero warnings and inspect empty, sparse, and populated states at desktop, intermediate, phone, and exact breakpoint-boundary widths in both shell layouts.
2. Confirm horizontal overflow appears only when useful content requires it, each scroll axis has one owner, and empty states center cleanly at full width.
3. Confirm long keys/IDs truncate cleanly with full-value tooltip or keyboard-accessible inspector, operational columns and filter controls stay legible, and badges/icons/text/actions share one visual baseline.
4. Inspect the diff for scope: no hard-coded string slicing, no broad global CSS, no unrelated styling, and no unrequested copy helpers.
