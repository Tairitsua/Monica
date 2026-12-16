# Blazor UI Best Practices

Use this reference for component binding, interaction ownership, retirement, JS interop and focus. Console controls live in `Monica.UI.Console` with public namespaces under `Monica.UI`. See [native controls](native-controls.md) for draft parsing, pickers and URL filters.

## 1. Component communication and dialogs

### 1.3 Component Communication

- **Explicit `@` on string parameters:** String-typed component parameters interpret unprefixed values as literal text (`Draft="@visit.Draft"`, `InspectedSessionId="@_inspectedSessionId"`), unlike non-string parameters. Always verify the live native input value or identity in the browser.
- **Reused component parameter resets:** Blazor retains omitted parameters across renders; property initializers run only on construction. Always pass transition flags explicitly (e.g., `IsChecking="false"` when a pending access check resolves to Denied) and use `@key` only when a fresh component lifetime is genuinely required.
- **Consistent `@ref` capture across branches:** When adjacent render branches reuse the same keyed child and the parent needs its reference for post-render interop, attach `@ref` in every branch that can produce that child so a live transition never leaves the reference null.
- For a URL-backed register, use `MoQuerySearch` and pass the applied query to `Query`. The field owns the editable draft. Verify a clear during composition or pending navigation, restoring a prior query and re-entering the same text. See [composing URL filters](native-controls.md#compose-url-filters).

### 1.4 Dialogs, menus and tabs

Use [Console dialogs and tabs](../../monica-ui-components/references/visual-components.md) for standard controls. Use [headless primitives](../../monica-ui-components/references/primitives.md) when the caller owns the markup.

- `MoDialog` and `MoSideSheet` render a native `dialog` whose title region supplies its accessible name. Set a localized `Title` or provide a visible heading in `TitleContent`. `MoDialogHeading` is presentation inside that region. Verify the name on the modal itself.
- Choose a safe first action. For destructive confirmation, an explicit `FocusSelector="[data-cancel]"` can point at a real cancel button. Keep the opener focusable. During pending work, use `aria-disabled="true"` with an admission check when disabling the focused opener would lose focus.
- When `DismissRequested` is supplied, the owner decides whether to close for Escape, the title button and backdrop requests. Update `Open` for an inline surface or cancel its hosted session. `DismissOnBackdrop="false"` restricts backdrop dismissal. `Dismissible="false"` blocks user dismissal while a guarded action is pending.
- Use `MoPopover` with menu behavior for commands. Keep native buttons or links for menu items. Use a non-menu popover for fields or general content. Name icon-only triggers on the button. Verify arrow navigation, Enter, outside dismissal and first Escape after both mouse and keyboard opening.
- On a cursor menu, capture the target and callback for that opening before awaiting a command. Reopening at the same coordinates can still represent another record. Restore focus to a live origin.
- `MoTabs` accepts `ActiveIndex` and `ActiveIndexChanged` for controlled selection. Without the callback the index is only the initial selection. Inactive panels normally unmount. Choose `KeepAlive` only when retaining their editors, subscriptions and resources is intentional. Verify tab focus through polling and inserted or reordered tabs.

## 2. Lifecycle Best Practices

### 2.1 Separate Data Initialization from DOM-Dependent JS Interop

Keep data loading in `OnInitializedAsync` / `OnParametersSetAsync` (leaving the component renderable while awaiting) and reserve `OnAfterRenderAsync` for DOM-dependent coordination. Remember `OnAfterRenderAsync` is re-entrant and does not auto-rerender when its task completes.

`ElementReference` parameters are render-time value copies: a parent `@ref` populated later in the same render does not update a child that already received `default`. Pass the child's own rendered element and locate its ancestor in JS, or explicitly trigger a parent render after `@ref` populates.

### 2.2 Bound Async Work to the Component Lifetime

Every incomplete `await` is a re-entry and disposal point. Stop admitting new work on retirement, read and cache `CancellationToken` while its `CancellationTokenSource` is live, and recheck cancellation/retirement before adopting results or invoking UI updates.

- **Retain and drain all admitted tasks:** Cancellation does not equal completion (especially for tokenless or cancellation-ignoring providers). Retain admitted data, parameter-sync, polling, focus, and clipboard tasks; cancel and independently drain every task before disposing the `CancellationTokenSource` or owned resources so one fault cannot abandon another.
- **Lock-safe reservation and teardown:** When admission and retirement share a lock, reserve each action's and teardown's completion via `TaskCompletionSource` (`RunContinuationsAsynchronously`) inside the lock, snapshot admitted work atomically, then release the lock before invoking async work, `Cancel()`, dialog `Close`, or callbacks (never assign `_disposeTask ??= DisposeCoreAsync()` inside a lock because its synchronous prefix runs immediately). Repeated `DisposeAsync` calls share the same completion.
- **Borrowed DI state vs component-owned sessions:** Circuit-scoped DI state is borrowed: components pass their token and drain their own work without disposing injected state. Component-created sessions follow explicit ownership and must be drained before disposal; see the page-state pattern (`$monica-architecture` → `references/page-state-pattern.md`). When an admitted persistence call intentionally runs uncancelled past route retirement, drain its producer and reconcile outcomes into borrowed draft state while suppressing retired UI calls.
- **Hosted dialog retirement.** `MoDialogs.Open<T>` immediately returns a `MoDialogSession`. Capture the intended target before opening. Await `Completion` for the accepted decision and `Value`. Recheck the current target and permission before applying a command. `Cancel()` retires an outstanding session and cannot reverse an accepted result.
- A dialog with business resources calls `Session.TryRegisterRetirement(RetireAsync)` once during initialization, before starting owned work. A false result declines admission. Share one idempotent cleanup task with component disposal. Observe `Session.Retirement` to drain registered work and see cleanup errors. It is distinct from the decision and from renderer disposal.
- Start cancellation of owned dialogs before waiting for work that depends on their decisions. A registered cleanup must complete independently of renderer disposal, its own retirement task and any action waiting for that task. Stop JS callback producers before releasing their .NET references.

### 2.3 Keep Single Ownership of JS Interop References

Fingerprint collocated JS modules in their owning RCL using `StaticWebAssetFingerprintPattern` (`Expression="#[.{fingerprint}]"`) and resolve URLs via `Assets["_content/YourLibrary/..."]` so exports stay matched across deployments.

For custom elements that run entirely in the browser, place one `<MoPageModule Asset="_content/YourLibrary/js/chart.js" />` on the owning Console page. Import `Monica.UI.Hosting`. Keep the asset key stable and use `@key` when rendering several modules in a loop. Direct entry includes the module in the prerendered document. [Prerendered state](https://learn.microsoft.com/aspnet/core/blazor/state-management/prerendered-state-persistence?view=aspnetcore-10.0) carries that URL to the interactive component. On first entry through the interactive router, the component imports the same fingerprinted URL. The browser caches the module for the document lifetime. Scope listeners to each element and release any external observers when it disconnects. This path does not return a JS object reference.

When a Console page needs exports on its **first interactive render**, render `<script type="module" data-mo-module src="@path"></script>` during prerender only. Use the same resolved URL with `new JsModuleSession(js, path, lifetime, JsModuleSession.DocumentResolver)`, `new MoElementModule(js, path, lifetime.Closed, JsModuleSession.DocumentResolver)` or a direct import via `js.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, path)`. Host startup waits for marked scripts before starting the circuit. On a streaming page, include required scripts in the first response, before asynchronous data arrives. Scripts in a later stream update can still be inside an inert template at startup. A cold visit then resolves the existing namespace synchronously. Repeating even a cached dynamic import on that first render can leave an outstanding browser reply when the user immediately goes back. Later interactive visits still import missing modules on demand. Keep optional features lazy. Each caller owns the JS object reference it acquires. A standalone primitive without a document resolver continues to use normal imports.

For a serialized module session in a Monica Interactive Server document, pass the scoped `Monica.UI.Hosting.UIBrowserLifetime` to `new JsModuleSession(js, path, lifetime)`. A closed circuit cannot acknowledge a browser call. A temporary disconnect keeps the session available for reconnect and the host’s configured JS timeout still applies. For direct interop that must drain before component disposal, wrap each call in `using var call = lifetime.StartCall();` and pass `call.Token` to the JS runtime. Dispose the source after the call. Never use the circuit token as a substitute for an individual component’s earlier retirement.

A component that only loads a module can retain the import itself. The task below completes only after the reference is adopted or a late result is released.

```razor
@implements IAsyncDisposable
@inject IJSRuntime JS

@code {
    private IJSObjectReference? _module;
    private Task? _loading;
    private bool _retired;

    protected override Task OnAfterRenderAsync(bool firstRender) =>
        firstRender && !_retired ? _loading = LoadAsync() : Task.CompletedTask;

    private async Task LoadAsync()
    {
        try
        {
            var path = Assets["_content/YourLibrary/Components/Example.razor.js"];
            var module = await JS.InvokeAsync<IJSObjectReference>("import", $"./{path}");
            if (_retired) await module.DisposeAsync();
            else _module = module;
        }
        catch (JSDisconnectedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _retired = true;
        if (_loading is not null) await _loading;
        var module = Interlocked.Exchange(ref _module, null);
        if (module is null) return;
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
- **Schema-owned configuration identities:** Use scanned schema `RelativePath` for commands, selection, and deep links and aliased field names for JSON—never reconstruct keys from CLR property names. Keep portable field/fragment validation distinct from complete-group save validation; see options and validation (`$monica-infra-configuration` → `references/options-and-validation.md`).
- **Visit-scoped Knowledge/RAG state:** Create state per visit via `KnowledgeBaseManagePageStateFactory` / `RAGManagePageStateFactory` (`action => InvokeAsync(action)`), await `Func<Task>` notifications, unsubscribe, and `DisposeAsync` with the page (do not register disposable page state as scoped DI). Reuse `AIAdministrationOperationLifetime` via `KnowledgePageSession` to drain producers, dispatch, and dialogs, capturing target base/document before confirmation. See Knowledge/RAG page state (`$monica-infra-ai` → `references/knowledge-and-rag.md#page-owned-management-state`).
- **Boundaries and storage:** Follow the result contract (`$monica-infra-execution` → `references/results.md`) at UI/facade boundaries (`IsSuccess()`/`IsFailure()` classify status; check `Data` separately and propagate caller cancellation). Use `IBrowserStorage` (scoped, auto-prefixed with `mo:`) loaded in `OnAfterRenderAsync` rather than raw JS storage calls; see [browser storage guide](browser-storage-guide.md).

## 8. Accessibility and Focus Mechanics

### 8.3 Choose the correct keyboard boundary

Use `MoSideSheet` for a modal inspector. Put the visible title and close action outside its scrollable body. Keep Tab inside an open modal and let Escape reach the innermost active popup first. After dismissal, return to the opening control or a stable destination when the row has disappeared. A nonmodal navigation panel may keep the rail and surrounding page accessible.

### 8.4 Serialize ARIA States as Strings

Always serialize ARIA boolean attributes (`aria-pressed`, `aria-expanded`, `aria-selected`, `aria-hidden`, `aria-disabled`) as literal `"true"` / `"false"` strings—binding a C# `bool` directly emits minimized attributes or omits them, breaking ARIA semantics and CSS selectors such as `[aria-pressed="true"]`:

```razor
<button type="button" aria-pressed="@(IsSelected ? "true" : "false")" @onclick="Select">
    @L["View:Select"]
</button>
```

Keep genuine HTML boolean attributes (`disabled`) bound to `bool`. Name a native icon button with `aria-label` and leave its decorative `MoIcon` unlabelled.

### 8.5 Preserve Focus Across Confirmations, Busy Dialog Actions, and Refreshes

- **Busy or post-action unavailable dialog buttons:** Setting native `Disabled` on a focused control inside a dialog drops focus to `document.body`, breaking Tab/Escape. Keep the action focusable with `aria-disabled="true"` and reject unavailable/duplicate admission in the handler.
- **Parent dialog focus after nested confirmation:** Keep temporarily busy openers focusable with `aria-disabled="true"`. When native restoration has no live target, focus a stable parent heading/control via native `FocusAsync` after render (draining the task on retirement and skipping if a newer confirmation owns focus).
- **Stable row identities across refreshes:** Native tables/grids can key rows by item instance, destroying an opener on DTO replacement. Retain a private presentation wrapper keyed by stable source identity and swap its current snapshot without altering public DTO equality.

### 8.7 Keep form popups and composers editable

- Form inputs need ordinary editing and Tab movement. A popover containing a search or form must preserve those keys. Test Escape with the trigger focused and again with the input focused. Reserve menu roles for command lists.
- **Contenteditable composers:** Restore session and draft generation atomically before accepting input, tag queued input with its originating generation so accepted sends clear only that generation, normalize Chromium `DIV`/`P` boundaries with caret offsets after IME composition, and exclude terminal-newline filler `<br>` nodes from logical text.
