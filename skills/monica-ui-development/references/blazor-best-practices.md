# Blazor UI Best Practices

This reference owns Monica-specific Blazor and MudBlazor v9 component mechanics: parameter/binding traps, native dialogs and menus, async component lifetime and teardown, JS interop ownership, visit-scoped state, ARIA serialization, and focus management.

## 1. Component Communication and Native Dialogs

### 1.3 Component Communication

- **Explicit `@` on string parameters:** String-typed component parameters interpret unprefixed values as literal text (`Draft="@visit.Draft"`, `InspectedSessionId="@_inspectedSessionId"`), unlike non-string parameters. Always verify the live native input value or identity in the browser.
- **Reused component parameter resets:** Blazor retains omitted parameters across renders; property initializers run only on construction. Always pass transition flags explicitly (e.g., `IsChecking="false"` when a pending access check resolves to Denied) and use `@key` only when a fresh component lifetime is genuinely required.
- **Consistent `@ref` capture across branches:** When adjacent render branches reuse the same keyed child and the parent needs its reference for post-render interop, attach `@ref` in every branch that can produce that child so a live transition never leaves the reference null.
- **Debounced input resets:** In MudBlazor v9, updating only the parent `Value` on a debounced `MudTextField` can leave stale input text visible while restoring rows. Capture `@ref` and await `ClearAsync()` before resetting the state owner (do not use the removed `TextUpdateSuppression` parameter); verify visible text, cleared pending debounce, and re-entering the same query.

For immediate URL-backed search in interactive server components, keep the native field in charge of the typing draft. Initialize it from the URL and explicitly restore it on Clear and browser history navigation. Treat the acknowledgements for the component’s own URL writes separately so those acknowledgements cannot restore an older query over fresh input. Verify uninterrupted burst typing, the committed URL, and the visible field after Back and Forward.

### 1.4 Native Dialog Headings

Use `Monica.UI.Shared.Components.Dialogs.MoDialogHeading` inside a native `MudDialog`'s `TitleContent` (or inside an intentionally headerless dialog's content) to give the modal a localized accessible name.

- **Why `MoDialogHeading` is required:** In MudBlazor v9, `MudDialog.UserAttributes` land on the content container rather than the outer `role="dialog"` element, so `aria-label` there does not name the modal. `MoDialogHeading` renders a unique visible heading and uses its own local JS module (draining late imports without mutating DOM on disposal) to assign `aria-labelledby` and `aria-modal` on the nearest native dialog.
- **Initial focus and Escape:** Choose initial focus through native `DefaultFocus` (for example, `DefaultFocus.FirstChild` focuses Reject when Reject precedes Approve) rather than competing with a child's first-render `FocusAsync`. Set `CloseOnEscapeKey` explicitly—MudBlazor v9 defaults it to `false`.
- **Keep async dialog openers focusable:** MudBlazor v9 captures `document.activeElement` when the focus trap mounts and restores focus on disposal. Disabling the opener before the dialog opens or closes drops focus to `document.body`. Capture the opener's identity before busy state begins, keep that specific native control enabled with `aria-disabled="true"` plus an admission guard, and release it after the owned dialog chain finishes.
- **Built-in `MudMenu` launchers:** MudBlazor v9 closes the menu and restores focus to its activator before invoking the item callback. Keep the activator enabled during the admitted dialog chain while guarding command items. Set `AriaLabel` on the icon menu rather than `UserAttributes` or outer `title` (user attributes land on the outer wrapper, not the focusable button).
- **First-Escape on mouse-open icon menus:** In MudBlazor v9.11.0, the portaled wrapper lacks `tabindex`, so Escape while the activator retains focus can be ignored. Bind `@bind-Open` (never read unbound `Open`) and handle Escape on a nonfocusable wrapper around the activator by awaiting `CloseAllMenusAsync()` while active and open.
- **Shared cursor context menus:** Give every opening a distinct identity (even A → B → A at identical coordinates), capture action/context/callbacks before awaiting, serialize native open/close tasks against latest desired state, and release close suppression in `finally`. Because MudBlazor v9 clears item registrations on close, key the rendered item/focus subtree to a presentation revision so coalesced close/reopen creates fresh registrations. On retirement, seal admission and drain already-started native work without waiting on caller-owned dialogs.

## 2. Lifecycle Best Practices

### 2.1 Separate Data Initialization from DOM-Dependent JS Interop

Keep data loading in `OnInitializedAsync` / `OnParametersSetAsync` (leaving the component renderable while awaiting) and reserve `OnAfterRenderAsync` for DOM-dependent coordination. Remember `OnAfterRenderAsync` is re-entrant and does not auto-rerender when its task completes.

`ElementReference` parameters are render-time value copies: a parent `@ref` populated later in the same render does not update a child that already received `default`. Pass the child's own rendered element and locate its ancestor in JS, or explicitly trigger a parent render after `@ref` populates.

### 2.2 Bound Async Work to the Component Lifetime

Every incomplete `await` is a re-entry and disposal point. Stop admitting new work on retirement, read and cache `CancellationToken` while its `CancellationTokenSource` is live, and recheck cancellation/retirement before adopting results or invoking UI updates.

- **Retain and drain all admitted tasks:** Cancellation does not equal completion (especially for tokenless or cancellation-ignoring providers). Retain admitted data, parameter-sync, polling, focus, and clipboard tasks; cancel and independently drain every task before disposing the `CancellationTokenSource` or owned resources so one fault cannot abandon another.
- **Lock-safe reservation and teardown:** When admission and retirement share a lock, reserve each action's and teardown's completion via `TaskCompletionSource` (`RunContinuationsAsynchronously`) inside the lock, snapshot admitted work atomically, then release the lock before invoking async work, `Cancel()`, dialog `Close`, or callbacks (never assign `_disposeTask ??= DisposeCoreAsync()` inside a lock because its synchronous prefix runs immediately). Repeated `DisposeAsync` calls share the same completion.
- **Borrowed DI state vs component-owned sessions:** Circuit-scoped DI state is borrowed: components pass their token and drain their own work without disposing injected state. Component-created sessions follow explicit ownership and must be drained before disposal; see the [page-state pattern](../../monica-architecture/references/page-state-pattern.md). When an admitted persistence call intentionally runs uncancelled past route retirement, drain its producer and reconcile outcomes into borrowed draft state while suppressing retired UI calls.
- **Native dialog lifecycle and retirement:**
  - Observe resource-producing dialog opens and JS imports to completion so late results arriving after retirement are closed/disposed rather than leaked.
  - Reserve a close-completion task before calling `DialogReference.Close` or `Dismiss` because either can resume consumers synchronously during its prefix.
  - During owned retirement, dispatch normal `Close` first; only if the result remains incomplete (e.g., an already-disposed `MudDialogProvider` unsubscribed) fall back to `Dismiss(DialogResult.Cancel())`. Never dismiss first on a live provider.
  - Capture the dialog component instance before awaiting `DialogReference.Result` (Escape or close button can finish `Result` before renderer disposal). Await idempotent component retirement after `Result` while preserving saved results (never convert a saved outcome into cancellation).
  - Keep opening-acknowledgement contracts separate from private result/component lifetime, pruning completed chains while retaining incomplete/failed ones for teardown.
  - Link child inspector lifetimes to both routed owner and parent dialog. Invoke `CancellationTokenSource.Cancel()` synchronously on the renderer (or explicitly dispatch callbacks) because `CancelAsync()` does not preserve the Blazor renderer synchronization context.
  - Initiate idempotent retirement of dialog and JS resource owners *before* awaiting page-level work that waits on their results or callbacks, preventing retirement deadlocks.

### 2.3 Keep Single Ownership of JS Interop References

Fingerprint collocated JS modules in their owning RCL using `StaticWebAssetFingerprintPattern` (`Expression="#[.{fingerprint}]"`) and resolve URLs via `Assets["_content/YourLibrary/..."]` so exports stay matched across deployments.

```csharp
@implements IAsyncDisposable
@inject IJSRuntime JSRuntime

@code {
    private IJSObjectReference? _module;
    private bool _disposed;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || _disposed) return;

        var module = await JSRuntime.InvokeAsync<IJSObjectReference>(
            "import", $"./{Assets["_content/YourLibrary/Components/Example.razor.js"]}");

        if (_disposed)
        {
            await DisposeModuleAsync(module);
            return;
        }

        _module = module;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        var module = Interlocked.Exchange(ref _module, null);
        if (module is not null) await DisposeModuleAsync(module);
    }

    private static async ValueTask DisposeModuleAsync(IJSObjectReference module)
    {
        try { await module.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
```

- Return the controller object directly from a JavaScript factory called with `InvokeAsync<IJSObjectReference>()`. Blazor wraps the result automatically. Use `DotNet.createJSObjectReference()` to pass a reference as an argument from JavaScript to .NET. For route-owned controllers, verify cleanup by leaving the route in a live browser after attachment.
- Drain or serialize active callers before disposing a detached `IJSObjectReference`, stop JS callback producers before disposing any `DotNetObjectReference`, and release any earlier acquisition before retrying a controller factory.
- Use a client-side `MutationObserver` for DOM cleanup rather than invoking DOM-mutating JS from `DisposeAsync`. Never swallow `ObjectDisposedException` on a locally owned interop reference—it signals a teardown race.
- For `ResizeObserver`-driven layout switching, keep observed root, coalesced measurements, and callbacks instance-owned; drop superseded updates that return to the in-flight mode, disconnect and drain callbacks on shutdown, and never share observers across overlapping routes. See [responsive ownership](monica-workbench-design-language.md#design-responsive-and-scroll-ownership-explicitly).
- Treat `OperationCanceledException` during reload/teardown as expected only when attributable to the owner's cancellation or verified circuit disconnection; unexpected cancellations or timeouts remain observable, and late successful imports must still be released.

## 5. State Management

- **Draft review and undo:** Capture originating route plus exact draft and validation-issue instances before review. Reject undo after route retirement, remove entries only when current state matches the captured object, and reconcile saves by applied request IDs so newer edits at the same path survive older completions.
- **Schema-owned configuration identities:** Use scanned schema `RelativePath` for commands, selection, and deep links and aliased field names for JSON—never reconstruct keys from CLR property names. Keep portable field/fragment validation distinct from complete-group save validation; see [options and validation](../../monica-infra-configuration/references/options-and-validation.md).
- **Visit-scoped Knowledge/RAG state:** Create state per visit via `KnowledgeBaseManagePageStateFactory` / `RAGManagePageStateFactory` (`action => InvokeAsync(action)`), await `Func<Task>` notifications, unsubscribe, and `DisposeAsync` with the page (do not register disposable page state as scoped DI). Reuse `AIAdministrationOperationLifetime` via `KnowledgePageSession` to drain producers, dispatch, and dialogs, capturing target base/document before confirmation. See [Knowledge/RAG page state](../../monica-infra-ai/references/knowledge-and-rag.md#page-owned-management-state).
- **Boundaries and storage:** Follow the [result contract](../../monica-development/references/result-type-guide.md) at UI/facade boundaries (`IsSuccess()`/`IsFailure()` classify status; check `Data` separately and propagate caller cancellation). Use `IBrowserStorage` (scoped, auto-prefixed with `mo:`) loaded in `OnAfterRenderAsync` rather than raw JS storage calls; see [browser storage guide](browser-storage-guide.md).

## 8. Accessibility and Focus Mechanics

### 8.3 Give Temporary Drawers a Modal Keyboard Lifecycle

Mount `MudFocusTrap` conditionally inside an open temporary `MudDrawer` (`DefaultFocus.FirstChild` with a first focusable Close control, keeping header outside the body scroll area). Conditional mounting saves opener focus on render and restores it on disposal—toggling `Disabled` on a permanently mounted trap does not. Route every dismissal path (Close, Escape, backdrop) through the same open-state callback.

### 8.4 Serialize ARIA States as Strings

Always serialize ARIA boolean attributes (`aria-pressed`, `aria-expanded`, `aria-selected`, `aria-hidden`, `aria-disabled`) as literal `"true"` / `"false"` strings—binding a C# `bool` directly emits minimized attributes or omits them, breaking ARIA semantics and CSS selectors such as `[aria-pressed="true"]`:

```razor
<button type="button" aria-pressed="@(IsSelected ? "true" : "false")" @onclick="Select">
    Select view
</button>
```

Keep genuine HTML boolean attributes (`disabled`) bound to `bool`. On MudBlazor v9 `MudMenu` icon activators, set `AriaLabel` directly rather than an outer `aria-label` attribute.

### 8.5 Preserve Focus Across Confirmations, Busy Dialog Actions, and Refreshes

- **Busy or post-action unavailable dialog buttons:** Setting native `Disabled` on a focused control inside a dialog drops focus to `document.body`, breaking Tab/Escape. Keep the action focusable with `aria-disabled="true"` and reject unavailable/duplicate admission in the handler.
- **Parent dialog focus after nested confirmation:** Keep temporarily busy openers focusable with `aria-disabled="true"`. When native restoration has no live target, focus a stable parent heading/control via native `FocusAsync` after render (draining the task on retirement and skipping if a newer confirmation owns focus).
- **Stable row identities across refreshes:** Native tables/grids can key rows by item instance, destroying an opener on DTO replacement. Retain a private presentation wrapper keyed by stable source identity and swap its current snapshot without altering public DTO equality.

### 8.7 Preserve Native Menu Activation for Form Popups and Composers

- **Itemless `MudMenu` form popups:** In MudBlazor v9.11.0, `MudMenu.HandleDismissalKeyAsync` returns immediately when `_menuItems.Count == 0`, and `_menu.scss` styles `div.mud-menu-activator` with `display: contents` (preventing a `role="button" tabindex="0"` wrapper from acquiring focus). Keep one semantic activator with a box-generating display (e.g., `inline-flex`), bind `@bind-Open`, add only Escape handling at the activator wrapper and portaled panel calling `CloseAllMenusAsync()`, and verify focus return (using scoped, lifetime-owned interop only if `FocusActivatorAsync` cannot reach the custom activator).
- **Contenteditable composers:** Restore session and draft generation atomically before accepting input, tag queued input with its originating generation so accepted sends clear only that generation, normalize Chromium `DIV`/`P` boundaries with caret offsets after IME composition, and exclude terminal-newline filler `<br>` nodes from logical text.
