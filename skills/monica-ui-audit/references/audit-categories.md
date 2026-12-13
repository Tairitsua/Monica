# Audit component lifetime and interaction

## P0 — Unsafe async component lifetime or JS interop ownership

Indicators:
- `OnAfterRenderAsync`, an event callback, a navigation callback, timer, or background task can remain incomplete while `DisposeAsync` disposes an `IJSObjectReference`, `DotNetObjectReference`, cancellation source, or other resource that its continuation later uses
- A nullable `IJSObjectReference` field is treated as usable merely because it is non-null; disposal leaves the disposed reference published, or initialization can publish a newly imported reference after disposal
- An async continuation touches component state, requests a render, or invokes JavaScript after an `await` without a component-lifetime cancellation/disposal check when the awaited operation can outlive the component
- Cancellation can abandon a resource-producing operation, such as a JS module import, without observing and disposing a late-created result
- Fire-and-forget work is untracked, uncancelable, or allowed to report exceptions outside the renderer's observed lifecycle task
- A component-owned callback/render delegate, event subscription, timer, or cancellation source remains attached after disposal begins
- A disposable transient service is injected into a component at all, or a scoped disposable intended to match component lifetime is resolved from the longer-lived app/circuit scope; manual disposal adds a second conflicting owner
- Multiple render/event paths can initialize, invoke, replace, or dispose the same JS module without explicit single ownership, serialization, or idempotent teardown
- A suspended menu action reads replacement context/callbacks, closes a newer opening, or overlaps native open/close work; same-record/same-coordinate reopening has no explicit admission identity, or a coalesced close/reopen reuses children after the primitive clears their native registrations
- `DotNetObjectReference.Create(...)` is passed inline to JavaScript or otherwise not retained and deterministically disposed by its .NET owner; JavaScript retaining the reference does not transfer disposal ownership unless an explicit, verified ownership contract says so
- `DotNetObjectReference` is disposed before every JS observer, event listener, animation-frame callback, or other callback producer that can invoke it has been stopped
- Per-component JavaScript state is stored in module globals or located with document-global selectors, so overlapping old/new component instances can mutate or tear down each other's state; queued animation frames, timers, or observers survive the JS session's cleanup
- `DisposeAsync` invokes JavaScript to mutate or clean up DOM that the renderer may already have removed; DOM cleanup should be owned by client-side `MutationObserver` logic
- Server-side JS module calls or disposal ignore expected circuit loss (`JSDisconnectedException`), or code broadly swallows `ObjectDisposedException` instead of repairing the ownership race

Fix: give the component/state owner one explicit lifetime. Mark it disposed and cancel ordinary lifetime-bound work before teardown; stop scheduling work and detach callbacks/render delegates; recheck lifetime after incomplete awaits; prevent new resource acquisitions; serialize with or drain existing users; then atomically detach shared references for teardown. Always observe resource-producing operations and dispose late-created references instead of publishing them. Stop JS callback producers before disposing their `DotNetObjectReference`, and dispose every resource once. Do not register component-consumed disposable transients. Prefer a non-disposable factory that creates a component-owned resource. Use an explicit component-owned DI scope only after inspecting the full dependency graph and proving it does not require services bound to the existing Blazor circuit scope. Keep JS session state per component/root and cancel all queued work during session cleanup. Use client-side `MutationObserver` for DOM cleanup. Catch `JSDisconnectedException` where server-circuit loss is expected. Do not catch `ObjectDisposedException` from a locally owned interop reference; repair the ownership and teardown ordering.

For Knowledge/RAG management, verify page creation through the public state factories and asynchronous retirement of the returned state, private poller, awaited renderer notifications, and owned dialogs. Facades remain borrowed from the circuit container. Probe retirement during a tokenless inventory read and delayed renderer dispatch, and stale selection A → B → A. Commands must retain the originating base/document across confirmation. A compact catalog's native focus continuation must check retirement and the intended selection after the awaited command; inspect actual `document.activeElement`. Use the owning [lifecycle contract](../../monica-ui-development/references/blazor-best-practices.md#5-state-management), without adding a second state owner or poll loop for the visual refactor.

## P1 — Custom overlays replacing MudBlazor primitives or missing keyboard behavior

Indicators:
- Custom dropdown/flyout/overlay markup with manual `@onmouseenter` / `@onmouseleave` / `@onclick` state machines
- Manual `_isOpen`, `_isHovered`, delayed-close `CancellationTokenSource` patterns
- Custom `<div class="dropdown-menu">` / `<div class="flyout-menu">` / `<div class="popover-panel">` instead of `MudMenu`, `MudPopover`, `MudDialog`, `MudDrawer`
- A prototype's plain `select` or browser date/time input is copied into the product even though a themed Monica or MudBlazor control already owns the interaction; the closed field matches but the opened control uses unrelated browser/operating-system chrome
- A temporary details overlay has no accessible identity, leaks keyboard focus, cannot close with Escape, or fails to restore focus; choosing `MudDrawer` alone does not establish dialog behavior
- Clicking a disabled native menu leaf moves focus to the document and strands Escape, or a custom label overrides its disabled appearance; verify inert activation and dismissal after the actual pointer click

Fix: use MudBlazor overlay primitives and inspect their exact source and runtime keyboard behavior. Add the missing focus/dismissal contract at the owning component where required, with trapping mounted only while open. Simple native buttons, links, and status-filter controls are valid; this category concerns overlay behavior, not all native interactive markup. Reference implementation: `NavBarDropdown.razor`, `NavBarMore.razor` in `src/UI/Monica.UI/Shell/Components/Layout/`. See the shared [interaction guidance](../../monica-ui-development/references/monica-workbench-design-language.md#preserve-interaction-and-runtime-state).

For prototype-derived form controls, follow [placeholder interpretation and verification](../../monica-ui-development/references/prototype-replication.md). Inspect the open picker/menu as well as its activator, and preserve localization, value/null semantics, timezone, required precision and validation when selecting the native component.

For a controlled native input with a separate reset action, verify both displayed text and the filtered model. Clear must empty the actual input, restore the results, and allow that same query to be entered again. Check pending debounce as well as settled input; row counts alone do not prove correct native control ownership. See [component communication](../../monica-ui-development/references/blazor-best-practices.md#13-component-communication) for the native reset path.

Inspect rendered native ARIA state values as well as the visual result. A direct C# boolean binding can minimize a true attribute to an empty value and omit false, leaving controls without a valid pressed/expanded/selected state and breaking their selected CSS. Emit explicit lowercase string values and verify keyboard activation and exactly the intended selected control; see [ARIA state serialization](../../monica-ui-development/references/blazor-best-practices.md#84-serialize-aria-states-as-strings).

Inspect string-valued component parameters in the rendered interface. A Razor attribute such as `SelectedModelKey="PageState.CurrentEmbeddingModelKey"` is a literal string; use `SelectedModelKey="@PageState.CurrentEmbeddingModelKey"` for the intended expression. Verify the actual model, loading stage, and error text rather than accepting a successful build as proof of binding. In browser checks, wait for a native selection's resulting state before the next dependent action; a click returning does not mean the Blazor server has applied it.

For an icon-only `MudMenu`, use its `AriaLabel` parameter to name the native activator. A lower-case `aria-label` user attribute labels the menu's outer wrapper instead. Inspect the actual button's accessible name and the live menu item semantics rather than assuming that every native item has a `menuitem` role.
