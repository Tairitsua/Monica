# Blazor binding, lifetime and focus

## 1. Bind the intended state

- Use `@` for expressions on string parameters. `Draft="@visit.Draft"` passes the value. `Draft="visit.Draft"` passes literal text. Check the live input and target identity.
- A reused child can retain omitted parameters. Pass transition flags explicitly, including `IsChecking="false"` when access checking ends. Use `@key` to identify a child or deliberately reset its lifetime.
- Capture `@ref` in every branch that can produce a child used by post-render work.
- Key native rows by stable identity, such as `<tr @key="row.Id">`. Replacing a snapshot then preserves the row and its focused control. For a grid that requires stable object instances, keep a private keyed wrapper and update its snapshot.

For drafts, dates and URL filters see [native controls](native-controls.md). For shared interaction behavior see [Console controls](../../monica-ui-components/references/visual-components.md) or [headless primitives](../../monica-ui-components/references/primitives.md).

## 2. Manage the component lifetime

### 2.1 Separate data from DOM work

Read initial data in `OnInitializedAsync` and parameter-dependent data in `OnParametersSetAsync`. Leave a renderable state before awaiting. Start DOM work and [interactive polling](auto-refresh-page-pattern.md) after render. `OnAfterRenderAsync` can be re-entered and its completion schedules no render.

An `ElementReference` passed to a child is a value copy. If the parent's `@ref` is populated later in the same render, the child still has `default`. Pass the child's own element and find the ancestor in JS, or rerender the parent once the reference exists.

### 2.2 Bound Async Work to the Component Lifetime

Give each operation one owner. Pass the producer to `OperationLifetime.RunAsync` to track it before it starts, including asynchronous publication. Here the visit owns the read and borrows the scoped state registered by `AddRepositoryUI()`. The state serializes its own transitions.

```razor
@using Monica.UI.Hosting
@using Monica.Repository.UI.State
@inject RepositoryDashboardState State
@implements IAsyncDisposable

@code {
    private readonly OperationLifetime _visit = new();

    protected override Task OnInitializedAsync() =>
        _visit.RunAsync(State.InitializeAsync);

    public ValueTask DisposeAsync() => _visit.DisposeAsync();
}
```

- **Re-entry.** After an incomplete await, recheck lifetime, target and request version before applying data, errors, busy state or focus. Use `TryApply` for short synchronous local updates that must exclude retirement. Keep callbacks and asynchronous work outside it. Serialize separately when order matters.
- **Retirement.** Unsubscribe and cancel dialogs before awaiting dependent work. `RetireAsync(cleanup)` closes admission, cancels, drains admitted operations and runs the first caller's cleanup once. Use `DisposeAsync()` when no additional cleanup is needed. Never await retirement from work on that lifetime. Use `TryRunAsync` for late callbacks and observe admitted tasks.
- **Ownership.** When a component creates a session that drains its own reads, await `session.RefreshAsync()` directly and dispose the session on navigation. Leave injected services with DI. See `$monica-architecture` → `references/page-state-pattern.md`.
- **Cancellation.** For replaceable reads, `_visit.RunAsync(LoadAsync, request.Token)` supplies an already linked token. Forward it. Drain dispatch, focus and clipboard work even when providers ignore cancellation. Observe each failure independently.

Capture a command's target before opening a dialog. Recheck identity and authorization before applying a decision. [Registered editor cleanup](../../monica-ui-components/references/visual-components.md#console-dialogs-and-announcements) must finish independently of renderer disposal and its own waiters.

#### Diagnose a disconnect during navigation

For `Operation lifetime retirement failed`, inspect the departing page's innermost exception. A second `RunAsync(_ => session.RefreshAsync())` treats session cancellation as foreign even if the caller catches it. Trace private deadlines too. Restore the caller's token only when the caller canceled and the exception carries the linked token. Preserve independent timeouts and unrelated cancellations.

Navigate away during initial load, during refresh and after completion. Verify the destination responds on the same circuit and ignores late results.

### 2.3 Choose a JS module owner

Fingerprint collocated modules in their RCL using `StaticWebAssetFingerprintPattern` with `Expression="#[.{fingerprint}]"`. Resolve the asset through `Assets["_content/YourLibrary/..."]`.

| Need | Owner and lifetime |
| --- | --- |
| Self-contained custom element in Console | Render `<MoPageModule Asset="_content/YourLibrary/js/chart.js" />` from `Monica.UI.Hosting` under Console providers. Keep the asset stable per instance. The document deduplicates URLs across prerender and interactive visits. Keep native controls usable if import fails. |
| Element effects that may overlap | Use [`MoElementModule`](../../monica-ui-components/references/primitives.md#retire-element-effects) and serialize updates if their order matters. |
| Serialized calls in a Monica Server circuit | Use `new JsModuleSession(js, path, lifetime)` from `Monica.UI.Hosting` with scoped `Monica.UI.Hosting.UIBrowserLifetime`. Dispose the session on retirement. |

If the **first interactive render** needs exports, the Host with `DocumentRecovery` can preload the module. Emit `<script type="module" data-mo-module src="@path"></script>` only during prerender, in the initial response before streaming updates. Use the same resolved URL with `new JsModuleSession(js, path, lifetime, JsModuleSession.DocumentResolver)` or `new MoElementModule(js, path, lifetime.Closed, JsModuleSession.DocumentResolver)`. Startup waits for marked scripts. The resolver reuses the namespace on cold entry and imports missing modules on later visits. Keep optional features lazy and use ordinary imports outside this host.

For direct circuit calls that disposal must drain, create `using var call = lifetime.StartCall();` per invocation and pass `call.Token` to the runtime. This preserves the configured timeout and signals permanent circuit closure. A temporary disconnect leaves the circuit alive. Component retirement can happen earlier and needs its own tracking.

Use a single logical asset key such as `_content/YourLibrary/js/panel.js`. In the HTML document, place `<ImportMap />` after the base element and before module scripts. Use `Assets[key]` in script sources. `JsModuleSession.DocumentResolver` maps document-relative paths to those same URLs and returns prepared namespaces synchronously. A module Worker needs its own entry resolution and cannot use the document map for its internal imports.

Console modules can use `downloadBlob(blob, fileName)` from `Monica.UI.Console/js/mo-download.js` for a finished Blob and `MoClipboard.copyText(text)` for text. The feature owns authorization, network streams and preview URL disposal. For linear keyboard navigation, `rovingIndex(key, current, count)` from `js/roving-index.js` clamps movement and returns -1 for an unrelated key or empty list. The control owns allowed keys, focus, tab stops, selection and activation.

### 2.4 Release a directly imported reference

For a standalone component that only imports a module, retain the task until it adopts or releases the reference. Real callers must also drain active uses before releasing the module.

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

Return a controller directly from a JS factory called with `InvokeAsync<IJSObjectReference>`. Use `DotNet.createJSObjectReference()` when passing a JS reference as an argument to .NET. Release earlier acquisitions before retrying.

- Stop callback producers before disposing a `DotNetObjectReference`. Use an element's disconnect callback or a `MutationObserver` for DOM cleanup.
- Keep `ResizeObserver` and pending measurements instance-local. Coalesce changes, drop superseded modes, disconnect and drain callbacks on exit. See [responsive ownership](monica-workbench-design-language.md#design-responsive-and-scroll-ownership-explicitly).
- Treat only confirmed disconnects and owner cancellation as expected teardown. Surface unexpected timeouts, cancellations and local `ObjectDisposedException` races.

## 3. Reconcile drafts and writes

- Capture the visit, draft and validation issue instances before review or undo. Ignore retired visits and remove only matching entries. Reconcile saves by applied request IDs so newer edits survive. If a write must finish after departure, await it and update shared state without touching the retired UI.
- For unsaved navigation and disconnects see `$monica-infra-ui` → `references/application-hosting.md#protect-unsaved-changes`. For Console preferences see [browser storage](browser-storage-guide.md).
- For configuration commands and links use schema `RelativePath` and for JSON use field aliases. See `$monica-infra-configuration` → `references/options-and-validation.md` for fragment and full-group validation.
- At facade boundaries check status and `Data` separately and propagate caller cancellation. See `$monica-infra-execution` → `references/results.md`.

## 4. Keep controls accessible

Serialize ARIA states as lowercase strings. A Razor Boolean can minimize or omit the attribute. Bind genuine HTML booleans such as `disabled` to `bool`. Name icon-only buttons on the button itself.

```razor
<button type="button" aria-pressed="@(IsSelected ? "true" : "false")" @onclick="Select">
    @L["View:Select"]
</button>
```

- Check the native dialog's accessible name. For destructive actions point `FocusSelector="[data-cancel]"` at a safe control. Contain Tab in modals and dismiss the innermost popup first. Exercise Escape, title close and backdrop while a command is pending.
- To retain a busy button's focus, use `aria-disabled="true"` and reject activation in the handler. Restore focus to the live opener or a stable parent control with `FocusAsync` after render. Skip stale requests.
- Use [`MoPopover` menu behavior](../../monica-ui-components/references/primitives.md#popovers-and-keyboard-navigation) for commands. Preserve typing and Tab in form popups. For [cursor menus](../../monica-ui-components/references/visual-components.md#shared-cursor-menus) capture the opening's target before awaiting. Check [tab identity](../../monica-ui-components/references/visual-components.md#tabs) through polling and reordering.
- For `contenteditable` restore the session and draft generation together. Tag queued input so a send clears only its own generation. After IME composition normalize Chromium `DIV` and `P` boundaries with caret offsets and exclude trailing filler `<br>` nodes from logical text.
