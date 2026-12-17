# Adaptive lists and tables

Use a native table when readers compare the same attributes across records. Choose a list of evidence rows when the primary task is inspecting one item at a time. Keep data, ordering and actions identical across layout changes. The example uses Console classes. Product supplies its own styling.

## Name the table and actions

Put the caption, column scope and `aria-sort` on the actual table elements. Give a scrollable region its own keyboard focus target and localized name when it has no suitable focusable descendant. Use stable keys for rows, preserve the active sort header during loading and keep the pager outside a horizontally scrolling region.

```razor
<div class="records">
    <div class="mo-table-scroll" tabindex="0" role="region" aria-label="@L["List:Results"]">
        <table class="mo-table">
            <caption>@L["List:Title"]</caption>
            <thead>
                <tr>
                    <th scope="col" aria-sort="@NameSort">
                        <button type="button" @onclick="SortByName">@L["List:Name"]</button>
                    </th>
                    <th scope="col">@L["List:State"]</th>
                </tr>
            </thead>
            <tbody>
                @foreach (var row in Rows)
                {
                    <tr @key="row.Id">
                        <th scope="row"><a href="@DetailsUrl(row.Id)">@row.Name</a></th>
                        <td data-label="@L["List:State"]">@row.StateLabel</td>
                    </tr>
                }
            </tbody>
        </table>
    </div>
</div>
```

Set `NameSort` to `ascending` or `descending` only while that column owns the ordering. Remove the attribute for an inactive column. Report loading and empty states with [content states](../../monica-ui-components/references/content-states.md) or a single full-width cell. Keep errors distinct from an empty successful response.

## Own the table edges

For an inset table, leave space inside its panel. For a flush table, let one outer surface own the radius and clip header, hover, selected row and pager paint to that edge. Keep inner corners square with CSS. Preserve focus rings and scrolling. Put padding on the cells, including the first and last column.

For stacked rows, draw a localized label from `data-label` only on cells that have one, for example with `td[data-label]::before { content: attr(data-label); }` inside the narrow rule. Keep real header associations and check how assistive technology reads the result. Inset both the label and value. A full-width empty cell stays outside the two-column treatment.

## Scroll only when the content requires it

Start with natural tracks and shrinkable parents. Reserve room for the complete action or timestamp before allocating remaining space to long identities. Constrain only the element that actually needs truncation.

```css
.records {
    container: records / inline-size;
    min-inline-size: 0;
}

.records :is(th, td) {
    overflow-wrap: anywhere;
    vertical-align: middle;
}

.records .key-preview {
    display: block;
    min-inline-size: 0;
    max-inline-size: 100%;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}
```

Provide a keyboard-accessible route or inspector for the complete identity. Keep the full value in search, selection, copy and command inputs. Avoid slicing strings to fit a column. Use a single `.mo-table-scroll` owner for an actual overflow axis. A fixed-height ledger can use that owner for both axes. Check sticky headers against that same scroll owner. A second scroller or clipping a page root can obscure actions and focus rings.

## Verify the actual responsive threshold

Measure the table's available width inside its shell, modal or split panel. Use a named container query when the owner can shrink independently of the viewport. Pick a threshold from the header, longest realistic values, localized labels and operation widths. Verify immediately below, at and above the threshold in both shell layouts and without a shell where supported.

- When rows reflow into labelled cells, release desktop column widths, fixed table layout and `colgroup` constraints at the same threshold. Keep header associations meaningful and expose sorting controls on narrow layouts.
- Give visible labels a natural wrapping width. Let the value and its parent shrink. Long machine keys may break anywhere inside the value. Preserve complete action labels and visible selection.
- Check empty, single-row, last-page and dense results. Compare both scroll dimensions, the painted header and final row, focus after sorting or paging, and the last action inside each dialog tab.

## Own server queries and selection

Capture filters, sort, page and page size as one request. Reset dependent pages when the search or sort changes. Apply a deterministic secondary ordering for equal values. Where the URL owns these fields, follow [URL filters](native-controls.md#compose-url-filters). For a local view, keep a single state owner.

Cancel superseded requests when supported and adopt only the active request's result, error and busy state. Test a slower first request followed by a faster second request, provider cancellation and exit during an uncancellable read. Drain admitted work according to [component lifetime](blazor-best-practices.md#22-bound-async-work-to-the-component-lifetime). When the total shrinks, bring the selected page back in range without triggering a refresh loop.

For a native select-all checkbox, derive partial selection from the eligible rows. Set the element's `indeterminate` property after render. Keep two-state activation and verify repeated Space toggles retain focus. Check the entire hit area against the cell edges.

Store selection by stable identity. Reconcile refreshed objects against the current domain and its selection policy. An item absent from the current server page can still be selected across pages. Distinguish deletion or an explicit Clear from a page transition. Confirm high-impact actions against the captured target and revalidate permission and availability before applying them.
