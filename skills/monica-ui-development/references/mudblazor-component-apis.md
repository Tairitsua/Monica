# MudBlazor component APIs

## Tables and Markdown

Use `TableAttributes` on `MudTable<T>` or `MudDataGrid<T>` for attributes that belong on the native `<table>`. Unmatched component attributes land on the outer container. Supply the accessible name through the page's localizer.

```razor
<MudTable T="OrderRow" Items="@orders" TableAttributes="@tableAttributes">
    @* Columns and row content *@
</MudTable>
```

Set `tableAttributes["aria-label"]` to the localized table name. For Markdown rendering, see [native Markdown theming](theme-css-guide.md#markdown-and-code-highlighting).

## Inputs and converters

A custom `MudFormComponent<T,U>` supplies its default converter through `GetDefaultConverter()`. Call `GetConverter()` to use the active converter. It selects the supplied `Converter` parameter or caches the component's default. Use `IReversibleConverter<TIn,TOut>` or `Conversions.From(forward, backward)` when the control must parse displayed text back into a value.

In a `MudBaseInput<T>` subclass, `SetValueAndUpdateTextAsync` updates the value and coordinates display text. Use `SetTextCoreAsync` for the text state and `SetValueCoreAsync` for the value state. Await `ResetAsync()` and `ValidateAsync()` when their outcomes determine the next operation.

`MudSelect<T>.SelectedValues` accepts an `IReadOnlyCollection<T?>?`. Publish the updated selection through the component's binding. `Range<T>` and `DateRange` expose read-only endpoints. Construct a new range when an endpoint changes, for example `new MudBlazor.Range<int>(start, end)`.

## Component operations

| Operation | API |
| --- | --- |
| Open a dialog and observe its result | Await `IDialogService.ShowAsync<TDialog>(...)`, then await the returned reference's `Result`. |
| Request confirmation | Await `IDialogService.ShowMessageBoxAsync(...)` and handle the nullable answer. |
| Expand or collapse data grid groups | Await `ExpandAllGroupsAsync()` or `CollapseAllGroupsAsync()` on the grid. |
| Clear a select or activate a tab | Await `ClearAsync()` on the select or `ActivatePanelAsync(...)` on the tabs. |

For a component-specific signature, resolve the package version used by the host through [dependency source lookup](repository-tooling.md#inspect-the-resolved-dependency-source).
