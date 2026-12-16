# Reuse shared visual components

Select the existing component by semantic meaning before writing page-local markup. These components ship in `Monica.UI` and require normal UI hosting from `$monica-infra-ui` (`references/application-hosting.md`). Callers supply localized text, admitted values, navigation targets, and business state; components own their geometry and interaction semantics.

For application-owned markup and styles, see [headless browser interactions](primitives.md) for dialogs, selection, popovers and keyboard navigation.

## Select a component

Visual instruments live in `Monica.UI.Shared.Components.Visual` (styled by `src/UI/Monica.UI/wwwroot/css/components/mo-visual-language.css`; never copy or override its fill/radius/padding in page CSS):

| Need | Component | Caller responsibility and boundary |
| --- | --- | --- |
| Emphasize a number or subject in prose | `MoValueMark` | Choose a `MoVisualRole` (`Third` uses `--mo-color-role-third` for a third categorical identity); use `Href` only for navigation, never as a button or filter toggle. |
| Localized finding with emphasized values | `MoRichFinding` | Supply unformatted resource `Template` (`L["..."].Value`) and ordered `Values` fragments. |
| Long identifiers in headings, menus, or rows | `MoIdentifier.Wrap` | Render `<code>@MoIdentifier.Wrap(key)</code>` for optional breaks at separators and word boundaries. Pass the original `key` to copy and lookup actions. |
| Single featured value and unit | `MoDisplayValue` | Supply formatted `Value`, optional `Unit`, and complete `AccessibleLabel`; `Compact` mutes the unit. |
| Page identity with context and actions | `MoPageMasthead` | Supply `Title`, optional `Icon`, `SealAccent`, `Crumb`, `Meta`, and `Actions`; the page owns action hierarchy. |
| Contiguous facts sharing a frame | `MoFactGrid` / `MoFact` | Supply localized labels and preformatted values (`mo-vl-facts--sheet` for inspectors, `mo-vl-facts--strip` for workbench strips). |
| State explanation with icon tile | `MoSemanticCallout` | Set `Severity`, optional `Title`, and `ChildContent`; `Compact="true"` fits inside drawers. |
| State or category filter | `MoFilterChip` | Supply `Label`, `Selected`, `SelectedChanged`, optional `Count` (zero stays operable) and `ShowDot`; `Pill="true"` selects capsule shape. |
| Copy an identifier or evidence | `MoCopyButton` | Supply `Value` (empty disables) and localized `Label`. `AsCommand="true"` renders a compact labelled command. Use `CommandVariant="Variant.Filled"` and `CommandColor="Color.Primary"` when Copy is the surface's primary action. |
| Page through filtered records | `MoCompactPager` | Supply 1-based `Page`, positive `PageSize`, filtered `Total`, and `PageChanged`. Hides on empty results. |
| Two contributions on one scale | `MoTwoRoleMeter` | Supply both values, `ScaleMaximum`, roles, and `AccessibleDescription` on one shared scale. |
| Ranked records with optional detail | `MoRankedLedger` / `MoLedgerRow` | Supply stable keys, provenance, and totals; set `OnRowSelected` only when clickable. |
| Compact ordered evidence or dot counts | `MoSpine` / `MoDotDistribution` | Use `MoSpine` for ordered stages and `MoDotDistribution` for small item-per-square populations. |
| Peer route rail inside a page family | `MoWorkbenchNavigation` | Pass localized `Label`, native anchors, and `aria-current="page"`; does not register routes or enforce auth. |

Shared workbench CSS helpers (applied directly on native MudBlazor/HTML controls without page-local overrides):
- `mo-workbench-container` around `mo-page-shell mo-page-shell--workbench` measures container-query breakpoints against available workspace width.
- Use `mo-vl-button` and `Ripple="false"` on workbench `MudButton` actions. Set `Class="mo-vl-button"` on a `MudMenu` with a labeled activator to apply the same button treatment. `mo-vl-icon-button` and `mo-vl-icon-button--regular` style icon buttons and icon menu activators.
- `mo-select-compact` + `PopoverClass="mo-select-compact-popover"` with `Dense="true"` and `MoIcons.ChevronDown` / `MoIcons.ChevronUp` style dense outlined `MudSelect` controls; `mo-vl-number-compact` styles compact numeric fields.
- `mo-vl-soft-action`, `mo-vl-search-clearable` / `mo-vl-search-clear`, and `mo-vl-dialog` (`--compact` / `--wide`) cover inline actions, search clear controls, and decision dialogs.

Related shared owners: `MoContentState` ([content states](content-states.md)), `MoTimeFormatter` ([page time display](time-display.md)), `MoJson` ([JSON](json.md)), `MoIcon` ([icons](icons.md)), and `MoDialogHeading` (localized accessible heading inside `MudDialog` `TitleContent`).

## Modal evidence side sheets

Use `Monica.UI.Shared.Components.Dialogs.MoSideSheet` for modal evidence inspectors. It composes native `MudDialog`, stays outside page scroll/container bounds, and owns focus, Escape/backdrop dismissal, viewport geometry, and body scrolling.

```razor
@using Monica.UI.Shared.Components.Dialogs

<MoSideSheet @bind-Open="_open" Title="@L["Inspector:Title"]">
    <ChildContent>@EvidenceContent</ChildContent>
</MoSideSheet>
```

Key contract points:
- **Inline vs service-opened:** bind `Open`/`OpenChanged` for inline sheets (accept `false` before reopening) or open via `IDialogService.ShowAsync<T>(title, parameters)` (in which case `Open` is ignored and the caller owns/closes the dialog reference on route retirement).
- **Regions:** `TitleContent` replaces the text heading; `HeaderContent` renders a stationary toolbar (`InsetHeader="true"` aligns gutters with `Compact="true"` and `mo-side-sheet--separated-header`); `ChildContent` scrolls; `FooterContent` holds stationary decisions.
- **Tabbed evidence:** supply `MudTabPanel` children via `TabPanels` and bind `ActiveTabIndex`; combine `InsetHeader` with `TabAccessory`, `WrapTabs="true"` (for narrow viewports), or `TonalTabs="true"` as needed.
- **Sizing & dismissal:** `Width` defaults to `480px` (capped at viewport); `Expanded` + `ExpandedWidth` toggles wider layout. Set `Dismissible="false"` while admitted work runs, or handle `DismissRequested` to intercept Close/Escape/backdrop (e.g., draft discard confirmation or URL cleanup).
- **Initial focus:** `FocusCloseOnOpen="true"` focuses Close for read-only sheets; `FocusHeadingOnOpen="true"` focuses the heading programmatically. Use `FocusSelector` when a field should receive initial focus.

## Shared cursor menus

Use `MoContextMenu<TItem>` for right-click context menus over MudBlazor menu/popover primitives. Supply page coordinates via `InitialX`/`InitialY` (`PageX`/`PageY`), retain `ContextItem`, clear `Visible` in `OnClose`, and increment `OpeningRevision` on every accepted right click so repeated clicks on the same record reopen reliably.

Always keep a keyboard-accessible alternative for important actions. Preserve the menu anchor's measurable box (never `display: contents`) so MudBlazor's viewport check does not push the popover offscreen.

## Compose a localized finding

Pass unformatted `.Value` from `IStringLocalizer` to `MoRichFinding` so translations can reorder `{0}` / `{1}` slots safely:

```razor
@using Monica.UI.Shared.Components.Visual

<p>
    <MoRichFinding Template="@L["Summary:Finding"].Value"
                   Values="@([CountMark(Total, MoVisualRole.Primary),
                              CountMark(Failed, MoVisualRole.Error)])" />
</p>

@code {
    private RenderFragment CountMark(long count, MoVisualRole role) =>
        @<MoValueMark Role="@(count == 0 ? MoVisualRole.Neutral : role)">@count.ToString("N0")</MoValueMark>;
}
```

`MoRichFinding` HTML-encodes surrounding text, treats malformed/formatted placeholders as literals, and accepts trusted caller `RenderFragment`s (or `MoRichFinding.Compose(...)` in C#). Never put HTML in resource strings or concatenate translated prefix/suffix fragments around links.

When a genuinely shared visual capability is missing, extend the shared owner rather than duplicating CSS into a page; see `$monica-ui-development` (`references/prototype-replication.md`).
