# Native form and filter controls

Start with the value contract and the document that owns it. The Console document supplies `.mo-*` styles, local query handling and the shared interaction outlets. Product can use browser controls on its own terms and import `Monica.UI.Primitives` for headless behavior. See the [shared component catalog](../../monica-ui-components/references/visual-components.md) and [headless interaction contract](../../monica-ui-components/references/primitives.md).

## Choose a native element

| Need | First choice | Verify |
| --- | --- | --- |
| Navigate to a resource | Anchor with a base-relative `href` | Open in a new tab, copy link, deploy below a path prefix |
| Run an action | `<button type="button" class="mo-button">` | Keyboard activation and an accessible name on the button |
| Edit a scalar | `label.mo-field` containing a label span and `.mo-input` | Label, errors, keyboard focus and unchanged draft through unrelated renders |
| Select one of a short, fixed list | `select.mo-input` with stable option values | Empty and removed values, localization and the open native picker |
| Toggle a boolean | `label.mo-check` with a checkbox | Checked state, disabled state and a single state writer |
| Search a large choice list | `MoCombobox` with `MoSelection<T>` | Search text, highlighted item, selected key and committed value stay distinct |
| Edit a date or local time | `date`, `time` or `datetime-local` input | Precision, optional values, offset and conversion policy |

A date-only value has no time zone. A `datetime-local` field supplies no offset. For a scheduled instant use the feature's declared time zone, handle invalid or ambiguous local times explicitly and choose `step` to match the stored precision. Use the [time display contract](../../monica-ui-components/references/time-display.md) for readouts. Native selection and calendar panels follow the browser and operating system.

Within a form, reserve `type="submit"` for the intended commit. Check validity and authorization again at the command boundary. Use `aria-describedby` to associate guidance and errors with the input. Serialize ARIA states as lowercase strings. Bind genuine HTML booleans such as `disabled` to Boolean expressions.

## Preserve an editable numeric draft

Browsers can expose incomplete number syntax as an empty value. If clearing a field inherits a default, an invalid edit must never become a request to inherit. Keep the raw text, interpret it in C# and display the error alongside the original text. Choose `inputmode="numeric"` for integers or `inputmode="decimal"` for decimal entry.

This example accepts a positive timeout up to 600 seconds. Its editor uses the current culture and treats a blank draft as inheritance.

```razor
@using System.Globalization

<label class="mo-field">
    <span>@L["Timeout:Seconds"]</span>
    <input class="mo-input" type="text" inputmode="decimal" @bind="_text" @bind:event="oninput"
           aria-invalid="@(TryRead(out _) ? "false" : "true")" aria-describedby="@_hint" />
    <small id="@_hint">@(TryRead(out _) ? L["Timeout:Inherit"] : L["Timeout:Invalid"])</small>
</label>

@code {
    private readonly string _hint = $"timeout-{Guid.NewGuid():N}";
    private string _text = "";

    private bool TryRead(out decimal? seconds)
    {
        seconds = null;
        if (string.IsNullOrWhiteSpace(_text)) return true;
        if (!decimal.TryParse(_text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var value)
            || value is <= 0 or > 600)
            return false;
        seconds = value;
        return true;
    }
}
```

Initialize the draft when the edit target changes. Keep validation side-effect free. Disable Save on parse failure and call the same parser in the submit path before using its output. Test blank input, `12e`, `--`, the smallest allowed value, a fractional value, the upper bound and a value just above it. Include rapid edits followed immediately by Save or Escape. If native changes and a save can cross a server round trip, capture the actual form values at submission and block duplicate admission until acknowledgement. An earlier render of a valid draft is insufficient evidence for a later click.

## Compose URL filters

When the URL owns an applied query, let the browser own the input draft. Use `MoQuerySearch` and pass the applied URL value back unchanged. Use a separate normalized copy for matching. A change to a free-text search normally replaces the history entry. A discrete filter normally adds an entry.

```razor
@using Monica.UI.Shared.Components.Navigation
@using Monica.UI.Shared.Components.Visual

<MoQuerySearch Query="@Query" Label="@L["List:Search"]" ClearLabel="@L["List:Clear"]"
               ResetKeys="page" />
<select class="mo-input mo-select-compact" value="@Sort" aria-label="@L["List:Sort"]"
        data-mo-query-key="sort" data-mo-default="name" data-mo-reset-keys="page">
    <option value="name">@L["List:Name"]</option>
    <option value="recent">@L["List:Recent"]</option>
</select>
<MoFilterChip Label="@L["List:Active"]" Selected="@(Status == "active")"
              data-mo-query-key="status" value="active" data-mo-toggle data-mo-reset-keys="page" />
<button type="button" class="mo-button" data-mo-reset-keys="q status page">@L["List:Reset"]</button>
```

Choose `QueryKey` when the search key differs from `q`. Include only genuinely dependent keys in the reset set. The owner reads the applied URL on navigation, including history traversal. Put authorization, filtering and paging on the server. The Console document composes each change against the browser URL. Omit a competing `@onclick`, `@onchange`, `@bind` or `SelectedChanged` writer on the same URL control. Keep edits, writes and navigation vetoes in their own interaction flow. Use [the lifecycle guidance](blazor-best-practices.md) when a filter starts asynchronous reads.

Keep detail links copyable with `<a href="@DetailUrl" data-mo-preserve-query="q sort">@RecordName</a>`. Listed keys follow the browser URL, including repeated values and removals. The link supplies the fragment and all other keys. Omit keys the link sets or clears. Only plain same-page activations qualify. Explicit targets, downloads, `data-enhance-nav="false"`, modified clicks and canceled clicks retain their usual behavior.

After sorting, open a record immediately. Check its ID, fragment, retained sort and original href in another tab.

Check a fast typing burst, composition, a clear during an in-flight change and both orders of a search combined with a toggle and a select. Verify the typed field, applied URL, results, focus, unrelated parameters, fragment and Back/Forward behavior. Navigate away, then type during the transition. Neither the old search nor its acknowledgement should change the destination URL.
