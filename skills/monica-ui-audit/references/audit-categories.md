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

## P1 — Interaction and browser state

Start with the production DOM, then compare the rendered role, name and keyboard behavior with the [native control contract](../../monica-ui-development/references/native-controls.md) and [headless primitives](../../monica-ui-components/references/primitives.md). A native button, select or date field is often the intended implementation.

### Focus and dismissal

- A noninteractive wrapper with only a click handler replaces a button or link. Keyboard users cannot reach the action or identify its state.
- The label lands on a wrapper instead of the actual button, textbox or dialog. Verify the browser accessibility tree. Check `aria-pressed`, `aria-expanded` and `aria-selected` as explicit strings. See [ARIA serialization](../../monica-ui-development/references/blazor-best-practices.md#84-serialize-aria-states-as-strings).
- Escape closes an editor behind an open selection, menu or confirmation. Tab leaves a modal or becomes trapped in a nonmodal panel. The opener is disabled before the browser can save it, or the focus target disappears during a refresh.
- A menu handles form editing as command navigation. A tab or popup is replaced during a polling update between pointerdown and click. Verify a real click while the update lands and check `document.activeElement` after dismissal.
- An in-flight confirmation can target a different row after a query change. Verify conditional rendering and service-level permission, then test cancellation, repeated activation and route retirement.

Inspect [dialogs and tabs](../../monica-ui-components/references/visual-components.md). For an application-owned interaction built from primitives, check that each attribute set has a single stable DOM owner, the opener is named, and the nearest popup owns Escape. A first-party business click handler may coexist with the headless attributes. URL filters use a single URL writer.

### Search, filters and edits

Check the field value, URL, applied results and focus separately. Delay both directions of the interactive circuit when testing latency. A network delay on static files alone does not exercise a live WebSocket. Use both Chromium and Firefox for IME events, selection, keyboard and history behavior when the task touches those interactions.

1. Enter a burst faster than the circuit round trip. Compose text, clear during an outstanding change, then enter the same text again. Verify the final string including nonblank whitespace. Distinguish a synthetic composition test from a platform IME session.
2. Change search, a select and a filter chip within one round trip, then reverse the order. Toggle one chip twice. Check grouped reset and Back/Forward. Unrelated keys and fragments must survive. After an ordinary link takes the user to another page, a late result must not reopen the old one.
3. For dependent actions, wait for the resulting state before invoking the next action. For a race probe deliberately vary the order. Verify loaded values when a string-typed Razor parameter could contain a literal expression.
4. For a nullable numeric draft, compare an explicitly cleared field with incomplete syntax such as `12e`. Confirm errors prevent submission, including immediate Enter. Check localized numbers, date precision and the scheduling time zone against the actual model.

Use [component communication](../../monica-ui-development/references/blazor-best-practices.md#13-component-communication) for binding and [prototype handoff](../../monica-ui-development/references/prototype-replication.md) for expected behavior. Capture observations on the opened control as well as its trigger.
