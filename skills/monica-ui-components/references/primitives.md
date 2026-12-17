# Headless browser interactions

Reference and import `Monica.UI.Primitives`. Serve its static web assets with interactive Blazor. Razor owns markup, button types, labels and CSS. No service registration, theme or global outlet is required. Supply readable content or an unavailable notice without JavaScript.

## Keep ownership local

Bind each stable element once. Bindings contain IDs, ARIA and `data-mo-*` metadata without event delegates. The combobox root and outer popover trigger own `inert` during setup. Keep unrelated controls outside. Resuming setup after a disconnect preserves existing handlers. Put click analytics on either side of `@attributes`. Do not override the reserved attributes, stop required events, or bind a second writer to the filter text. Keep all popup elements inside the modal's subtree. Apply layout styles only to visible items, for example `[role="option"]:not([hidden])`.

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

`FocusSelector` targets initial focus inside the dialog. A mounting control receives focus when ready unless the user moved elsewhere.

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

Initialize the draft from your catalog, for example `_region = new MoSelection<int>(choices, selectedKey)` where each entry is a `MoChoice<int>(key, localizedLabel, id)`. Implement `Task SaveAsync(MoChoice<int> accepted)` using the accepted value. Submit only through the bound commit button. An unrelated form submit or click callback does not wait for this queue. The commit control stays inert for an empty or unavailable selection. Pending commits stop if their button disappears or becomes disabled before dispatch. Bind `disabled` for business conditions and recheck them in `SaveAsync`.

Keep the notice and review button together inside the root. A rejection blocks queued writes. A Blazor reconnect signal or 15 seconds without a reply makes the outcome unknown. The operation may still finish. Review is refused during execution. Successful review reads the draft without replaying any command.

Use `ReviewRequested` to reconcile durable operations by ID. The server owns authorization, optimistic concurrency and duplicate prevention. Test by cutting the connection after a write starts and verifying that review alone never writes.

## Popovers and keyboard navigation

Use `MoPopover` with a stable ancestor bound to `parts.Root`, a type-button trigger bound to `parts.Trigger` and a descendant `popover="manual"` element bound to `parts.Popup`. Use `disabled` for caller state. When a pending operation needs to restore focus to its opener, use `aria-disabled="true"` on the trigger. This blocks local opening by click and arrow keys while retaining focusability. Guard any business callback separately because the browser still dispatches its events. Do not replace the main trigger node after mounting. Submenu buttons can be added to an existing menu.

When a document already imports `_content/Monica.UI.Primitives/popover.js`, an anchored menu can also be mounted entirely in the browser. Allocate `MoPopoverParts.CreateMenu()` once per menu, use the same `Root`, `Trigger` and `Popup` attributes and call the module’s `mount(root.id)` after attaching the children. A custom element can schedule this in a microtask and check `isConnected` before mounting. Removing the root releases the listeners. Leaf actions still belong to the page. Use `MoPopover` for cursor anchoring or a .NET dismissal callback.

Keyboard focus leaving an anchored non-menu popup and its trigger dismisses it. A button with `type="button" data-mo-popover-close` dismisses the popup and restores trigger focus. Use it for an explicit close or for actions that always close. Keep rejection-sensitive actions separate. `Dismissed` also runs on explicit close, so avoid changing command data from that callback.

For a command list enable `Menu` and use labeled menu popovers. Render native buttons with `role="menuitem" tabindex="-1"` and normal click callbacks. For checkable commands use `menuitemcheckbox` or `menuitemradio` with caller-owned `aria-checked`. All three roles share arrow navigation and close the anchored menu on activation. Bind each nested trigger and popup to the pair returned by `parts.Submenu(stableKey)`. Escape steps back one level and restores trigger focus. For a cursor menu, supply `At`, omit the outer trigger, and retire the keyed instance after dismissal or successful action.

For manual-activation tabs bind the attributes of `MoTabList` to the tablist. Supply button tabs, a single selected tab stop, the associated panels and activation handlers. Arrow keys, Home and End move focus locally. Enter and Space activate the focused button.

## Retire element effects

Use `MoElementModule` for a component-local module that only decorates its DOM. Construct it once with the injected `IJSRuntime` and the module URL. In a Monica Interactive Server component, inject `Monica.UI.Hosting.UIBrowserLifetime` and pass its `Closed` token as the third argument, for example `new MoElementModule(JS, script, BrowserLifetime.Closed)`. Await `InvokeVoidAsync("attach", root)` from the component lifecycle and dispose the owner when the component retires. The owner shares one import, releases late references and preserves script failures. Calls can overlap. Serialize updates in the caller if order matters.

The optional token signals permanent circuit closure. Keep it live during component disposal and temporary disconnection so a reconnected browser can finish releasing the reference. A live browser timeout remains visible to the caller. Standalone consumers without a closure signal can omit the token and rely on the runtime timeout.

Check `root?.isConnected` before installing listeners. A handler attached only to the element needs no explicit browser teardown. For window listeners, timers or observers, import `onDetach` from `_content/Monica.UI.Primitives/element-lifetime.js` using the relative ES module path from your asset. Call `onDetach(root, cleanup)` once per stable root. The cleanup runs when the root leaves the document. Keep writes, response bodies and callback handles with their operation owner. Their lifetime may extend beyond a visual update.
