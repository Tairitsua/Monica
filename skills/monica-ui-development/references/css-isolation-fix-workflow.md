# Diagnose Blazor CSS isolation

Inspect the rendered element, its nearest scoped HTML ancestor, the compiled selector, and the actual stylesheet request. A class passed to a component can reach its rendered root without carrying the caller's scope attribute. Native markup written in the current Razor file normally carries that scope directly.

## Find the owner

| Observation | Check |
| --- | --- |
| No component rule in DevTools | Confirm the `.razor.css` filename, project build and stylesheet loaded on this document. |
| Selector exists but matches nothing | Compare its `b-…` scope with attributes on the rendered elements. Verify selector direction and the actual DOM ancestry. |
| Rule matches and loses | Inspect specificity, import order, inline declarations, state attributes and active breakpoints. |
| Rule wins but nothing changes | Inspect inherited custom properties, computed values, overflow owners, clipping, containing blocks and the element actually painting the surface. |

A packaged Razor class library contributes a scoped bundle. Check the actual link on the selected surface and the response body, including a host mounted below a prefix. `Monica.UI.Console` supplies the Console theme. `Monica.UI.Content` owns its Markdown styles. A page consuming Content needs its stylesheet and scoped bundle on that document. A clean Product page can intentionally omit Console styles.

## Prefer local markup

Target native elements owned by the same Razor file directly. When a child control becomes a native element, revisit every selector that crossed its old boundary. For example, `.region ::deep select` can match selects in nested children. Use `.region > select` when that is the actual relationship. Compare the emitted scope and winning declarations at each breakpoint before removing an override.

```razor
<label class="region">
    <span>@L["List:Region"]</span>
    <select class="mo-input" @bind="SelectedRegion">
        @foreach (var region in Regions)
        {
            <option value="@region.Key">@region.Label</option>
        }
    </select>
</label>
```

```css
.region {
    display: grid;
    gap: .375rem;
    min-inline-size: 0;
}

.region > select {
    min-inline-size: 0;
    max-inline-size: 100%;
}
```

Prefer a documented parameter or inherited CSS variable when styling a child. For example, `--mo-icon-size` on a link can size its decorative `MoIcon` while the link keeps its own hit area.

## Reach child markup deliberately

Use a real scoped ancestor with `::deep` when the target belongs to a child component. This rule changes only the layout of the field supplied by the child.

```razor
<div class="region-filter">
    <MoQuerySearch Query="@Query" Label="@L["List:Search"]" />
</div>
```

```css
.region-filter {
    min-inline-size: 0;
}

.region-filter ::deep mo-query-search {
    inline-size: 100%;
    max-inline-size: 24rem;
}
```

Inspect the compiled rule. The scoped attribute belongs on `.region-filter`, followed by a descendant combinator and `mo-query-search`. A component tag does not create a wrapper element by itself. A fragment with no rendered ancestor cannot anchor a descendant selector. Raw SVG or HTML fragments also lack the caller's scope attributes.

## Check overlays in their actual subtree

A browser top-layer dialog or popover keeps its DOM ancestry. A service-opened dialog is rendered at its outlet and can be outside the opener's subtree. Put content layout rules in the editor's own scoped stylesheet. Use `Width`, `TitleContent`, `FooterContent` or supported CSS properties on the shared surface for its geometry. Keep a nested popover inside the modal subtree so focus and dismissal policies apply.

## Prove the correction

Verify the intended element in light and dark modes and below the owner's narrow threshold. Inspect inactive and active states, keyboard focus, disabled appearance and long localized content. Check both scroll dimensions. Exercise the same shared component outside the target page to detect a broad override. See [adaptive lists and tables](adaptive-list-table-pattern.md) and [theme CSS](theme-css-guide.md).
