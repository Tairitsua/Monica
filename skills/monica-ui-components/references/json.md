# JSON viewing and editing

Use `Monica.UI.Shared.Components.Json.MoJson` from `Monica.UI.Console` for JSON evidence and drafts. The Console document supplies localization, theme assets, interactivity and `MoClipboard.copyText` with or without Shell. No additional editor package is required.

## Display a value or edit a draft

```razor
@using Monica.UI.Shared.Components.Json

<MoJson Value="@snapshotJson" Label="@L["Payload"]" />

<MoJson @bind-Value="draftJson" ReadOnly="false" Rows="12"
        Label="@L["Arguments"]" Disabled="@saving"
        ValidationChanged="OnSyntaxChanged" />

@code {
    private string draftJson = "{}";
    private bool syntaxValid;
    private void OnSyntaxChanged(MoJsonValidation result) => syntaxValid = result.IsValid;
}
```

`Value` is the exact caller-owned source. The default read-only mode displays an indented projection; the toolbar switches to raw source without publishing `ValueChanged`. Copy forwards the original source, including whitespace, rather than the projection or line numbers; the platform clipboard can normalize line endings. Set `FormatOnDisplay="false"` when physical source layout is evidence, such as a configuration file. Use `AllowPlainText="true"` for content that legitimately includes non-JSON tool output or state-store values: JSON is highlighted, other content stays encoded plain text with a neutral status. Do not use this option to hide errors in a JSON-only editor.

Set `ReadOnly="false"` to edit. The native textarea retains selection, undo, IME and normal Tab navigation; it scrolls horizontally rather than wrapping. Syntax colors and the optional gutter track its scroll. No library intercepts keyboard shortcuts. Explicit Format and Minify commands change the bound draft only when it is valid JSON; invalid and empty drafts remain intact. Formatting preserves numeric lexemes and duplicate properties, and keeps Unicode readable. Text is always Razor-encoded, including values containing HTML; the formatting encoder never turns source into trusted markup.

Syntax validation is strict `System.Text.Json` parsing with its default depth limit of 64. Comments, trailing commas and additional root values are rejected. `ValidationChanged` publishes changed syntax evidence on initialization, external value replacement and local edits. `MoJsonValidation` distinguishes valid JSON, empty input and invalid input, with parser details and **one-based UTF-8 byte positions**, not character columns. A scalar such as `null`, a string or an array is valid JSON. When a screen owns a separate plain-text field with its own toolbar, `MoJson.TryFormat(source, out formatted)` checks the same strict syntax and supplies the same indented projection. Keep the source on failure when the field accepts plain text. Callers still own schema/root-shape validation, form admission, access checks, redaction, save behavior and persistence; the editor has no form submission side effects. In particular, retain the configuration module's redaction baseline and analyzed-draft gates.

## Configure the toolbar and search

The default toolbar includes format/raw, line-number visibility and copy; read-only mode also offers wrapping. Editing offers format and minify. `ShowLineNumbers` defaults to true, `WrapLines` to false and `FormatOnDisplay` to true. These set initial/local presentation state and resynchronize when their parameter value changes. `Rows` defaults to 10 and clamps to 2–40 for editing. `MaxHeight` defaults to `420px`; overflow stays inside the code region. `ShowToolbar` and `ShowStatus` default to true. Hide chrome deliberately for a nested preview, rather than restoring module-specific highlighting or formatting controls. Keep `Label` and `Placeholder` localized at the caller.

A specialized read-only viewer can pass `SearchText` for case-insensitive literal highlights. `ReadoutChanged` reports the displayed projection's line count and the number of non-overlapping matches. Matches stay within a line and can span syntax tokens. Copy still uses the exact source.

## Ownership and verification

Read-only instances load no editor script. Editable instances share one module per Console document. Each editor synchronizes its own scroll and keeps the native text visible until the highlighted projection matches the draft. If the module fails to load, editing still works. The component waits for any active clipboard write on disposal.

Check invalid drafts, external replacements, exact-source copy and long lines. With two editors open, scroll one, toggle line numbers, and switch it to read-only and back. Verify the other draft is unchanged. Leave during a pending import and check the server log after circuit disposal.
