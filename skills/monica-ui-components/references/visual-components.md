# Reuse shared visual components

These controls use the `Monica.UI.Console` document and styles. The page supplies localized text, authorized data, destinations and business state. For custom markup and styling see [interaction primitives](primitives.md).

## Select a component

Import `Monica.UI.Shared.Components.Visual` for the following instruments. Keep their geometry and fills in `mo-visual-language.css`.

| Task | Component and inputs |
| --- | --- |
| Emphasize values in prose | `MoValueMark` takes a `MoVisualRole` (`Third` for a third category). Use `Href` for navigation only. For translated sentences use [`MoRichFinding`](#compose-a-localized-finding). |
| Wrap long identifiers | `<code>@MoIdentifier.Wrap(key)</code>` adds break opportunities. Copy and look up the original `key`. |
| Feature one value | `MoDisplayValue` takes formatted `Value`, optional `Unit` and a complete `AccessibleLabel`. `Compact` mutes the unit. |
| Identify a page | `MoPageMasthead` takes `Title` and optional `Icon`, `SealAccent`, `Crumb`, `Meta` and `Actions`. |
| Show a snapshot time | Give `MoCaptureStamp` the last successful `DateTimeOffset` in `At`. Set `Stale` after a refresh failure. It uses the [configured display zone](time-display.md). |
| Group facts | Give `MoFactGrid` localized `MoFact` labels and formatted values. Use `mo-vl-facts--sheet` for inspectors or `mo-vl-facts--strip` for strips. |
| Explain a state | Give `MoSemanticCallout` a `Severity`, optional `Title` and `ChildContent`. `Compact` fits drawers. |
| Copy evidence | `MoCopyButton` takes `Value` (empty disables) and localized `Label`. `AsCommand` shows text. For a primary command set `CommandVariant="filled"` and `CommandTone="primary"`. |
| Highlight search terms | `MoSearchHit` encodes plain `Text` and matches literal `Terms` using ordinal case-insensitive comparison. Earliest wins, then longest. |
| Compare contributions | Give `MoTwoRoleMeter` both values, one `ScaleMaximum`, roles and an `AccessibleDescription`. |

For peer routes, `Monica.UI.Shared.Components.Navigation.MoWorkbenchNavigation` takes a localized `Label` and native anchors with `aria-current="page"` on the active route. The host owns routing and access.

For the built-in runtime diagnostics, `MoRuntimeWorkbench` wraps the masthead, `MoRuntimeNavigation` and content. Give the navigation component the current route in `Current` without its query. Set `Role` to preserve exact ownership between instances and exceptions. Authorize any custom `Actions` separately.

Use only the current authorized capture for `MoRuntimeNavigation`. Pair `HealthStatusCode` with `HealthAttention` (all non-healthy checks), `RoleAttention` with `RoleTone`, and `InstanceAttention` with `InstanceTone` from the same role scope. Use `MoVisualRole.Error` if any affected role or resource is unhealthy. A successful probe can still have degraded checks. Pass zero for an observed empty count. Leave unavailable signals null, including `RetainedExceptions` when retention is disabled. Navigation must never run a probe or load another page’s evidence. Hide the capture and its signals if read access is revoked.

For abbreviated values, supply a complete localized reading once in `<span class="mo-visually-hidden">…</span>`. Hide only the duplicate visual text with `aria-hidden="true"`. Assistive technology can ignore `aria-label` on a generic span.

## Filter and page results

- `MoFilterChip` takes `Label`, `Selected` and optional `Count` (zero remains operable unless the caller passes `disabled`), `ShowDot` and `Pill`. Use `SelectedChanged` for local state. For URL state supply `data-mo-query-key` and `value`, optionally `data-mo-toggle`, and omit the callback.
- `Monica.UI.Shared.Components.Navigation.MoQuerySearch` takes `Label` and the applied `Query`. `QueryKey` defaults to `q`, `Placeholder` to the label. `ClearLabel` adds a clear button that refocuses `InputElement`. See `$monica-ui-development` → `references/native-controls.md#compose-url-filters` for browser bindings, resets and history.
- For server-driven changes, keep one `Monica.UI.Shared.Services.MoQueryNavigation` per workbench. Call `Set` with query deltas or compose a URL from `Target`. Subscribe to location changes, skip intermediate acknowledgements when `Observe` returns false and unsubscribe on disposal. Resolve any navigation veto first. Only use this for same-page filters.
- `MoCompactPager` takes 1-based `Page`, positive `PageSize`, filtered `Total` and `PageChanged`. It hides empty and single-page results by default. `ShowSinglePage` keeps a single page visible. `ShowBoundaryButtons` adds first and last controls. Give each register its own localized `Label`.

## Workbench sizing

- Wrap `mo-page-shell mo-page-shell--workbench` in `mo-workbench-container` for width measurement.
- Add `mo-vl-button` to `mo-button` for a 34px action or use `data-size="small"` for 28px. Combine `mo-icon-button mo-vl-icon-button` for 24px or add `mo-vl-icon-button--regular` for 30px. A `mo-menu` with a direct button trigger can carry the density class.
- Apply `mo-select-compact` to `select.mo-input` or its field, `mo-vl-number-compact` to numeric inputs, `mo-vl-soft-action` to inline actions and `mo-vl-search-clearable` with `mo-vl-search-clear` to clearable search.
- A `MoDialog` with `mo-vl-dialog` accepts `mo-vl-dialog--compact` or `mo-vl-dialog--wide`. An explicit `Width` takes precedence.

### Native workbench markup

The combinations below are supported Console markup. Treat other descendants and feature-specific selectors as implementation details. Use theme tokens for colors. Keep custom values and selectors scoped to the owning feature.

- Apply `mo-table mo-table--compact` to a native table, and keep narrow-screen reflow or scrolling with the page that owns its columns.
- Use `mo-vl-badge--count mo-vl-badge--muted` for a quiet count. Use `mo-vl-inspector-heading mo-vl-inspector-heading--compact` on a sheet heading. Keep its `tabindex="-1"` and focus selector together.
- For a row of facts with detail, use `dl.mo-vl-facts.mo-vl-facts--strip` with a `div.mo-vl-fact` per metric, a `dt.mo-vl-fact-role`, the value in a `dd` and optional context in `dd.mo-vl-fact-detail`. For labeled inspector rows, use `dl.mo-vl-facts--sheet` with each `dt` and `dd` inside `div.mo-vl-fact-row`.
- Group toggle buttons with `mo-vl-segment` and set `aria-pressed` on each button. For dense status filters pass `Pill ShowDot Class="mo-vl-chip--instrument"` to `MoFilterChip`. For a read-only status combine `mo-vl-status` with a semantic role class and an optional `mo-vl-status-dot` beside the label.
- Use `mo-form` on a group of form fields and `mo-chip-list` for wrapping status chips. For secondary text, `mo-text` supports `mo-text--lead`, `mo-text--label` and `mo-text--caption`. Use isolated CSS for field grids and feature-specific layouts.

## Console dialogs and announcements

Use `Monica.UI.Shared.Components.Dialogs`. `AddUIConsole()` registers scoped `MoDialogs` and `MoNotifications`. The interactive Console root renders `MoDialogOutlet` and `MoNotificationOutlet`. A custom root needs the same services and outlets. Each editor renders its own `MoDialog` or `MoSideSheet`.

For an inline editor, bind `Open` and supply a localized `Title` or `TitleContent` containing a visible heading such as `MoDialogHeading`. `ChildContent` scrolls. `FooterContent` stays visible. The same owner decides all title-bar, Escape and backdrop requests. With `DismissRequested`, explicitly set `Open` to false or cancel the session after approval. Decline by leaving the surface open. Use `DismissOnBackdrop="false"` to ignore backdrop clicks or `Dismissible="false"` to block all user dismissal while working. The [headless modal contract](primitives.md) covers browser-local submission locks.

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

- Ask a localized, plain-text question with `await Dialogs.ConfirmAsync(title, message, confirmLabel, cancelLabel, danger: true)`. Cancel receives initial focus. Pass `target: recordId` to show a plain-text identifier separately from the consequences. Use `OpenConfirmation` when the owner needs the handle.
- Announce localized text with `Notifications.Publish(message, MoNoticeKind.Success)`. New notices appear in the active modal. Opening a second modal leaves earlier transient notices at their source. Persistent alerts follow the active modal. Closing an outlet returns outstanding notices to the next active outlet. The queue retains at most five items. Info and Success expire after six seconds on screen. Hovering over a notice or focusing its close button pauses expiry until both leave. The remaining time follows the notice when its outlet closes. Reduced motion hides the countdown and preserves expiry. Warning and Error stay until dismissed or evicted.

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

Pass unformatted `.Value` from `IStringLocalizer` to `MoRichFinding` so translations can reorder `{0}` and `{1}` slots.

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

For missing shared capabilities see `$monica-ui-development` → `references/prototype-replication.md#extract-migrate-and-delete`.
