# Embedded diagnostic text

Use `StackTraceViewer` inside an existing interactive page or dialog. The host supplies an authentication state provider. Grant `StackTrace.View` to readers and authorize the captured data in the owning facade before rendering it. A denied viewer shows a localized access notice and renders neither the trace nor the copy action.

```csharp
builder.AddMonica(monica =>
{
    monica.AddUIConsole();
    monica.AddStackTraceUI();
});
```

Keep `app.UseMonica()` and `app.MapMonica()` in the Web host. `AddStackTraceUI()` registers the parser, permission and localization without adding a route. `AddUIConsole()` supplies styles and the clipboard helper. Shell is optional. A custom document needs those styles and `_content/Monica.UI.Console/js/mo-clipboard.js`.

```razor
@using Monica.UI.StackTrace.Components

<StackTraceViewer Message="@capturedText" />

@code {
    private string? capturedText;
}
```

## Read the complete source

Pass the authorized, redacted string via `Message`. It may contain a complete `Exception.ToString()` capture, a stack alone or plain diagnostic text. Keep record identity, source, capture errors and freshness visible in the caller. Infer causality and frame counts only from evidence that supports them. Highlighting is best effort.

The viewer encodes the original text in order, including unmatched fragments, blank lines and indentation. If highlighting fails, the full text remains readable. Null and empty input show an absence state. Whitespace-only input stays copyable.

Wrapping starts enabled. `AllowRawView` defaults to `false`. Enable it to let readers switch between Highlighted and Raw. A different `Message` restores wrapping and highlighting. Rerendering the same source preserves the reader's choices.

Give the containing region `min-width: 0` and let the page or dialog own vertical scrolling. With wrapping off, the code pane scrolls horizontally and the toolbar stays accessible.

## Copy and lifetime

Copy submits the exact source present at activation in either view. Native clipboard APIs may normalize line endings. Success requires confirmation from the clipboard helper. Refusal or failure offers manual copying.

The viewer allows one copy at a time. Changing the source clears feedback and prevents stale results from appearing, even if the same text returns. Disposal waits for an admitted write. It cannot undo a completed browser write.

## Display module option diagnostics

Pass the captured `ModuleOptionDiagnostics` projection as `Diagnostics` to `Monica.UI.Shared.Components.Diagnostics.ModuleOptionDiagnosticsPanel`. Never pass live options or an ad hoc JSON dump. The panel ships in `Monica.UI.Console` independently of the `Monica.Core.UI` workbench. For a caller see `src/Messaging/Monica.EventBus.UI/Components/EventBusProviderOptions.razor` in Monica.
