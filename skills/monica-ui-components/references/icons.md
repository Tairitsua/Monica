# Render icons and supply control glyphs

Use `Monica.UI.Icons.MoIcon` for a standalone SVG and `MoIcons` for the shared catalog. Both ship in `Monica.UI.Console`; there is no icon-specific module registration, provider, JavaScript, icon font, or runtime download. A host using the shell still follows normal UI shell setup in `$monica-infra-ui` (`references/shell-and-access.md`) for its application lifecycle and styles.

```razor
@using Monica.UI.Icons

<MoIcon Icon="@MoIcons.Search" />
<MoIcon Icon="@MoIcons.Copy" Size="16px" />

<button type="button">
    <MoIcon Icon="@MoIcons.Save" /> @L["Actions:Save"]
</button>
<button type="button" aria-label="@L["Actions:Close"]">
    <MoIcon Icon="@MoIcons.Close" />
</button>
```

`L` in these examples is the component's module-owned localizer, with the shown action keys present in its resources. An icon inside a labeled control is decorative; the button or link owns its accessible name, keyboard behavior, focus, disabled state, click handling, hit area, and tooltip.

| MoIcon parameter | Contract |
| --- | --- |
| `Icon` | Trusted SVG body fragment; null, empty, or whitespace produces no output. |
| `Size` | Optional CSS length such as `16px` or `1em`. Omitted sizing uses `--mo-icon-size`, with a `20px` fallback. |
| `Label` | Optional localized accessible name for a meaningful standalone image. Blank values mean decorative. |
| `Class`, `Style` | Presentation extensions on the root SVG. Color inherits through `currentColor`. |
| `AdditionalAttributes` | Unmatched SVG attributes, for example `data-*` hooks. Component-owned class, style, view box, fill, focusability, role, and label/hidden semantics take priority. |

MoIcon uses a fixed `0 0 24 24` view box and `focusable="false"`. By default it emits `aria-hidden="true"`. A nonblank `Label` instead emits `role="img"` and an encoded `aria-label`. Use `Label` only when the graphic independently conveys information; localize it through the owning module's resources. Adding a click handler to an SVG does not provide button semantics.

`MoIcons.Search` and the other catalog properties return SVG body strings without an outer `<svg>`. Render the fragment inside `MoIcon`. A native button owns focus, activation, accessible naming and disabled state.

Category registrations and `PageNavigationRegistration` accept the icon fragment directly.

```csharp
using Monica.UI.Icons;
using Monica.UI.Shell.Models;

var tools = registry.RegisterLocalizedCategory<ExampleResource>(
    "example.tools",
    "Navigation:Tools",
    icon: MoIcons.Sliders);
registry.AddPage<ExampleSearchPage>(new()
{
    Title = UIRegistryText.Localized<ExampleResource>("Navigation:Search"),
    Navigation = [new(tools, MoIcons.Search, 10)]
});
```

Use this inside the module's `ConfigureNavigation(...)` callback for a page with a concrete primary route. See `$monica-infra-ui` → `references/shell-and-access.md#contribute-module-navigation-and-routes` for route and resource setup.

## Preserve size and inherited color

Outline fragments inherit `currentColor` and use round caps and joins. The default stroke is 1.5 units on the 24-unit canvas. Adjust `--mo-icon-size` and `--mo-icon-stroke-width` on a containing element for a denser context. An explicit `Size` sets the dimensions of that icon.

Set status color on the owner using a semantic token such as `var(--mo-color-error)` so disabled, selected and high-contrast states can adjust it. Pair a status glyph with localized text or a meaningful label. Use a real checkbox for selection and native buttons for pager controls. Keep the checkbox state and page changes in the consuming page.

## Catalog sources and trusted input

The public catalog contains selected Lucide assets and Monica-authored glyphs, including the Shell drawings. Applications do not need npm or access to Lucide's servers. `MonicaIcon` remains the separately owned theme-aware brand mark.

Only pass reviewed developer assets to `Icon`. The component renders the fragment as markup; it does not sanitize uploaded SVG or arbitrary service responses. Custom application fragments must follow the same 24-unit body contract, including self-contained paint and no scripts, external references, or event handlers. For catalog maintenance, source imports, and visual review, follow MoIcon authoring in `$monica-ui-development` (`references/moicon-authoring.md`).
