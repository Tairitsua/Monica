# Headless browser interactions

Reference `Monica.UI.Primitives` and import `Monica.UI.Primitives` in the caller. The package supplies browser behaviors and a local selection model. Your Razor controls the DOM, labels, native button types and CSS. Serve the package's static web assets and use an interactive Blazor root. No service registration, theme, or application-level outlet is required.

## Keep ownership local

Bind each supplied attribute set once to a stable element. These sets contain identity, ARIA and `data-mo-*` metadata without event delegates. The outer popover trigger also manages `inert` during setup. Ordinary business handlers such as click analytics may appear on either side of `@attributes`. Do not override the reserved attributes, stop required events, or bind a second writer to the filter text. Keep all popup elements inside the modal's subtree. Apply layout styles only to visible items, for example `[role="option"]:not([hidden])`.

```razor
@if (_open)
{
    <MoModal Context="panel" DismissRequested="RequestClose" Dismissible="@(!_saving)">
        <dialog @attributes="panel.Dialog" closedby="none" aria-label="@L["Editor:Title"]">
            <button type="button" @attributes="panel.Close">@L["Editor:Close"]</button>
            @EditorBody
        </dialog>
    </MoModal>
}
```

Remove the component when the owner accepts a close request. Leave it mounted while deciding or to refuse dismissal. The topmost modal handles Escape even if disabling the focused field moved focus to the document body. Nested controls consuming Escape must prevent its default in the browser. Set `DismissOnBackdrop="false"` to ignore backdrop clicks while retaining Escape and explicit close requests. Before a server round trip, local form code can temporarily set the presence attribute `data-mo-busy` on the dialog to block Escape, backdrop and title requests. Remove the attribute after acknowledgement and continue to check permission and busy state in the owner.

## Commit only an acknowledged selection

Keep one `MoSelection<T>` per editor. Keys identify choices independently of their labels and position. Use immutable catalogs and call `ReplaceChoices` when availability or labels change. A removed draft key retains its last label and cannot be committed. Use `Reset` for an authoritative replacement. Re-key the component if changing the draft instance.

```razor
<MoCombobox T="int" State="_region" Context="parts" CommitRequested="SaveAsync">
    <section @attributes="parts.Root">
        <label>@L["Region:Label"] <input @attributes="parts.Input" autocomplete="off" /></label>
        <button type="button" tabindex="-1" @attributes="parts.Toggle">@L["Region:Show"]</button>
        <div popover="manual" @attributes="parts.List" aria-label="@L["Region:Label"]">
            @foreach (var row in parts.Options)
            {
                <div @key="row.Choice.Key" @attributes="row.Attributes">@row.Choice.Label</div>
            }
            <span hidden @attributes="parts.Empty">@L["Region:Empty"]</span>
        </div>
        <button type="button" @attributes="parts.Commit">@L["Region:Save"]</button>
        <div hidden role="alert" @attributes="parts.Unconfirmed">
            @L["Region:Unconfirmed"]
            <button type="button" @attributes="parts.Review">@L["Region:Review"]</button>
        </div>
    </section>
</MoCombobox>
```

Initialize the draft from your catalog, for example `_region = new MoSelection<int>(choices, selectedKey)` where each entry is a `MoChoice<int>(key, localizedLabel, id)`. Implement `Task SaveAsync(MoChoice<int> accepted)` using the accepted value. Submit only through the bound commit button. An unrelated form submit or click callback does not wait for this queue.

After a rejection or uncertain reply, review reads back the draft and requires another deliberate action. Set `ReviewRequested` to reconcile with the authoritative record when necessary. The owner still handles resource authorization, optimistic concurrency, duplicate writes and ambiguous persistence outcomes.

## Popovers and keyboard navigation

Use `MoPopover` with a stable ancestor bound to `parts.Root`, a type-button trigger bound to `parts.Trigger` and a descendant `popover="manual"` element bound to `parts.Popup`. The interactive outer trigger stays inert until the local listeners are attached. Use `disabled` for caller state. When a pending operation needs to restore focus to its opener, use `aria-disabled="true"` on the trigger. This blocks local opening by click and arrow keys while retaining focusability. Guard any business callback separately because the browser still dispatches its events. Do not replace the main trigger node after mounting. Submenu buttons can be added to an existing menu.

A button with `type="button" data-mo-popover-close` dismisses an anchored popup locally and restores focus to its trigger. Use it for an explicit close or for actions that always close. Keep rejection-sensitive actions separate. `Dismissed` also runs on explicit close, so avoid changing command data from that callback.

For a command list enable `Menu` and use labeled menu popovers. Render native buttons with `role="menuitem" tabindex="-1"` and normal click callbacks. For checkable commands use `menuitemcheckbox` or `menuitemradio` with caller-owned `aria-checked`. All three roles share arrow navigation and close the anchored menu on activation. Bind each nested trigger and popup to the pair returned by `parts.Submenu(stableKey)`. Escape steps back one level and restores trigger focus. For a cursor menu, supply `At`, omit the outer trigger, and retire the keyed instance after dismissal or successful action.

For manual-activation tabs bind the attributes of `MoTabList` to the tablist. Supply button tabs, a single selected tab stop, the associated panels and activation handlers. Arrow keys, Home and End move focus locally. Enter and Space activate the focused button.
