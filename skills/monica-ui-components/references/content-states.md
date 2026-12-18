# Content states

Use `Monica.UI.Shared.Components.States.MoContentState` from `Monica.UI.Console` when a loading, empty or unavailable state replaces a results region. If a refresh retains useful data, keep the data visible and show progress or failure alongside it.

```razor
@using Monica.UI.Shared.Components.States

<MoContentState Loading="true">
    <progress aria-label="@L["Common:Loading"]"></progress>
    <p>@L["Common:Loading"]</p>
</MoContentState>
```

The caller supplies localized content, starts and cancels work, and handles recovery actions. `Loading` defaults to `false`. Enable it for busy and polite status semantics. Supply a progress indicator if needed. Keep failed reads distinct from a successful empty response.

The component centers its content and leaves scrolling to the container. Use `Compact` in a nested card or table and `AlignStart` for a leading icon and recovery action. A wrapper can own the border, scrolling or remaining height. Avoid applying another layer of padding around the state.

In a native table, put the state in one `<td>` with `colspan` equal to the number of visible columns. Keep the whole row outside the stacked label and value layout. See `$monica-ui-development` → `references/adaptive-list-table-pattern.md#own-the-table-edges`.
