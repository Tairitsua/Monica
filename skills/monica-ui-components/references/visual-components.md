# Reuse shared visual components

Select the existing component by semantic meaning before writing page-local markup. These components ship in `Monica.UI.Console` and require normal UI hosting from `$monica-infra-ui` (`references/application-hosting.md`). Callers supply localized text, admitted values, navigation targets, and business state; components own their geometry and interaction semantics.

For application-owned markup and styles, see [headless browser interactions](primitives.md) for dialogs, selection, popovers and keyboard navigation.

## Select a component

Visual instruments live in `Monica.UI.Shared.Components.Visual` (styled by `src/UI/Monica.UI.Console/wwwroot/css/components/mo-visual-language.css`; never copy or override its fill/radius/padding in page CSS):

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
| Copy an identifier or evidence | `MoCopyButton` | Supply `Value` (empty disables) and localized `Label`. `AsCommand="true"` renders a compact labelled command. Use `CommandVariant="filled"` and `CommandTone="primary"` when Copy is the surface's primary action. |
| Mark literal search terms | `MoSearchHit` | Supply authorized plain `Text` and the filter's `Terms`. Razor encodes every part. Matching is ordinal and case insensitive. The earliest match wins and ties prefer the longest term. |
| Search a route-backed register | `MoQuerySearch` | In `Monica.UI.Shared.Components.Navigation`, pass a localized `Label` and optional `Placeholder`. Supply `ClearLabel` to show a localized clear button that returns focus to the field, or omit it for native search behavior. Bind `Query` to the current URL value. `QueryKey` defaults to `q`. Set `ResetKeys` to a space-separated list such as `page connected` to remove related values. The browser uses Blazor replace navigation after composition and 180 ms of inactivity or a native change. Blank input removes the key. Input from a departing page is ignored once the browser path differs from the path rendered by `NavigationManager`. After rendering, use `InputElement` to restore focus or bind an owner-scoped keyboard shortcut. Keep filtering and authorization on the server. |
| Change a plain URL filter | `select.mo-input` | Supply `value` from the URL, `data-mo-query-key` for the key and optionally `data-mo-default` for an option that removes the key. `data-mo-reset-keys` lists dependent keys separated by spaces. `data-mo-replace` replaces the current entry. The Console document owns change handling. Reserve this for URL filters, away from edits or writes. |
| Set or toggle a URL filter | `button type="button"`, `input type="checkbox"` or `MoFilterChip` | Pass `data-mo-query-key` with `value`. A checkbox writes its value when checked and removes the key when unchecked. An absent or empty value removes the key. On buttons add `data-mo-toggle` to remove a matching value on the next click. Use `data-mo-reset-keys` to clear related filters, including on a reset button without a query key. `data-mo-replace` replaces the current history entry. Omit `@onclick` and `SelectedChanged` on these filters. |
| Combine server-side filters | `MoQueryNavigation` | Keep one instance per workbench. Use `Set` for query deltas or build the next filter URL from `Target`. Call `Observe` on each location change and skip intermediate acknowledgements. Use for same-page filters without navigation vetoes. |
| Page through filtered records | `MoCompactPager` | Supply 1-based `Page`, positive `PageSize`, filtered `Total`, and `PageChanged`. Hides on empty results. Give each pager its own localized `Label` when a page contains multiple registers. Set `ShowBoundaryButtons` to `true` to include first and last page controls alongside previous and next. The default is `false`. |
| Two contributions on one scale | `MoTwoRoleMeter` | Supply both values, `ScaleMaximum`, roles, and `AccessibleDescription` on one shared scale. |
| Ranked records with optional detail | `MoRankedLedger` / `MoLedgerRow` | Supply stable keys, provenance, and totals; set `OnRowSelected` only when clickable. |
| Compact ordered evidence or dot counts | `MoSpine` / `MoDotDistribution` | Use `MoSpine` for ordered stages and `MoDotDistribution` for small item-per-square populations. |
| Peer route rail inside a page family | `MoWorkbenchNavigation` | Pass localized `Label`, native anchors, and `aria-current="page"`; does not register routes or enforce auth. |

Shared workbench CSS helpers

- Wrap `mo-page-shell mo-page-shell--workbench` in `mo-workbench-container` to measure the available width.
- Add `mo-vl-button` to `mo-button` for a 34px action or use `data-size="small"` for 28px. Combine `mo-icon-button mo-vl-icon-button` for a 24px target or add `mo-vl-icon-button--regular` for 30px. The density class can also live on a `mo-menu` wrapper with a direct button trigger.
- Apply `mo-select-compact` to `select.mo-input` or its enclosing field. The native popup keeps platform behavior. Use `mo-vl-number-compact` for a compact numeric input.
- Use `mo-vl-soft-action` for inline actions, `mo-vl-search-clearable` and `mo-vl-search-clear` for clearing search. A `MoDialog` with `mo-vl-dialog` accepts `mo-vl-dialog--compact` or `mo-vl-dialog--wide`. An explicit `Width` takes precedence.

Related shared owners: `MoContentState` ([content states](content-states.md)), `MoTimeFormatter` ([page time display](time-display.md)), `MoJson` ([JSON](json.md)), `MoIcon` ([icons](icons.md)), and `MoDialogHeading` (localized accessible heading inside `MoDialog` or `MoSideSheet` `TitleContent`).

Give related actions or values a named group when its purpose needs to be announced. For a compact count or an abbreviated value, supply the complete localized reading once with `<span class="mo-visually-hidden">…</span>` and mark only the duplicate visual text `aria-hidden="true"`. A generic span can lose its `aria-label` in the accessibility tree. In Razor, render ARIA boolean values as strings, for example `aria-pressed="@(selected ? "true" : "false")"`.

## Console dialogs and announcements

Use `Monica.UI.Shared.Components.Dialogs`. The interactive Console root registers scoped `MoDialogs` and `MoNotifications` and renders one `MoDialogOutlet` and one `MoNotificationOutlet`. A root outside that host needs the same registrations and outlets. Content components render their own `MoDialog` or `MoSideSheet`.

For an inline editor, bind `Open` and supply a localized `Title` or `TitleContent` containing a visible heading. `ChildContent` scrolls. `FooterContent` stays visible. The same owner decides all title-bar, Escape and backdrop requests. With `DismissRequested`, explicitly set `Open` to false or cancel the session after approval. Decline by leaving the surface open. Use `DismissOnBackdrop="false"` to ignore backdrop clicks or `Dismissible="false"` to block all user dismissal while working. The [headless modal contract](primitives.md) covers browser-local submission locks.

Use `MoCommandPalette` for a service-opened search dialog. Pass its localized title to `MoDialogs.Open`, provide one `input[role=combobox]` with `data-mo-query` set to the rendered query, and keep a stable listbox with keyed option buttons. Each option needs a unique id, `tabindex="-1"` and its activation callback. Increment `Revision` when replacing results. The browser handles highlighting, scrolling and Enter on the acknowledged results. Recheck access before acting on a selected page.

For service-owned editors, inject `MoDialogs`. Opening returns a session immediately. The editor receives it as a cascading parameter and completes it with `Session.Accept(value)` or `Session.Cancel()`. The owner can cancel its own pending session on retirement.

```csharp
var editor = Dialogs.Open<PolicyEditor>(title, new Dictionary<string, object?>
{
    [nameof(PolicyEditor.Policy)] = policy
}, new MoDialogOptions { Width = "42rem" });
var result = await editor.Completion;
if (result.Accepted && result.Value is Policy updated)
    await SaveAsync(updated);
```

A session captures its opening parameters. Keep draft state inside the editor and supply owner-managed cancellation to long-running operations. Completion reports the first decision and does not wait for renderer disposal. If the caller depends on completed cleanup, register one idempotent task factory with `Session.TryRegisterRetirement(RetireAsync)` during editor initialization. Start work only after successful registration. Reuse that task in component disposal. The caller observes cleanup and faults by awaiting `editor.Retirement` after the decision. Never wait for renderer disposal inside the callback.

Successful navigation cancels pending sessions by default. Use `CloseOnNavigation = false` only when the caller outlives that navigation.

- Ask a localized, plain-text question with `await Dialogs.ConfirmAsync(title, message, confirmLabel, cancelLabel, danger: true)`. Cancel receives initial focus. Use `OpenConfirmation` when the owner needs the handle.
- Announce localized text with `Notifications.Publish(message, MoNoticeKind.Success)`. New notices appear in the active modal. Opening a second modal leaves earlier transient notices at their source. Persistent alerts follow the active modal. Closing an outlet returns outstanding notices to the next active outlet. The queue retains at most five items. Info and Success expire after six seconds on screen. Warning and Error stay until dismissed or evicted.

## Modal evidence side sheets

Use `MoSideSheet` for a modal inspector. `HeaderContent` places a stationary toolbar below the heading. `InsetHeader` aligns its gutters with the body. `Width` defaults to 480px and is capped by the viewport. `Expanded` applies `ExpandedWidth` without replacing the dialog. Use `FocusHeadingOnOpen` or `FocusCloseOnOpen` for read-only evidence. Otherwise `FocusSelector` targets an initial field.

```razor
<MoSideSheet @bind-Open="_open" Title="@L["Inspector:Title"]"
             @bind-ActiveTabIndex="_index" Compact InsetHeader WrapTabs>
    <TabPanels>
        <MoTab Label="@L["Inspector:Summary"]">@Summary</MoTab>
        <MoTab Label="@L["Inspector:Events"]" Count="@Events.Count">@Log</MoTab>
    </TabPanels>
</MoSideSheet>
```

## Tabs

Declare `MoTab` directly in `MoTabs` or a side sheet's `TabPanels`. Use `Label` for the localized name, `LabelContent` for a custom label, and `Accessory` on `MoTabs` or `TabAccessory` on the sheet for adjacent controls. Give each dynamic panel a stable, unique `PanelKey` to preserve its component identity across insertions and reordering. An in-flight click follows the key to its current position. Without a key, activation requires the same position and label. Disabled and removed tabs ignore pending clicks.

Bind `ActiveIndex` on `MoTabs` or `ActiveTabIndex` on a sheet for a controlled zero-based selection. Without a change callback the index initializes local state. Disabled or missing selections fall back to the first enabled tab. Arrow keys, Home and End move focus locally. Enter or Space activates the focused tab. Inactive content unmounts by default. Use `KeepAlive` on `MoTabs` to retain all panel drafts.

## Shared cursor menus

Use `Monica.UI.Shared.Components.ContextMenu.MoContextMenu<TItem>`. Pass `PageX` and `PageY` through `InitialX` and `InitialY`, retain `ContextItem`, clear `Visible` in `OnClose`, and increment `OpeningRevision` on every accepted right click. `Label` supplies the localized accessible menu name. Retain a keyboard-accessible alternative for important actions.

A leaf runs its captured action, then `OnItemClick`, then `OnClose` if the opening remains current. Faults propagate. A dismissal or replacement suppresses stale completion callbacks. Arrow keys navigate enabled commands and branches. Escape closes one layer at a time. Shortcut text is descriptive only.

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
