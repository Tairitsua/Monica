# Theme and language in the shell

Configure host defaults for theme, color mode, shell layout, and localization inside `builder.AddMonica(...)` (and complete the Web host with `app.UseMonica()` and `app.MapMonica()`):

```csharp
using Monica.UI.Shell.Models;
using Monica.UI.Theming;

builder.AddMonica(monica =>
{
    monica.AddUI(options =>
    {
        options.DefaultTheme = MonicaThemeKind.Default;
        options.DefaultDarkMode = false;
    });
    monica.AddUIShell(options =>
    {
        options.DefaultNavigationLayout = ShellNavigationLayout.Sidebar;
        options.ShowLanguageSwitcher = true;
    });
    monica.AddLocalization(options => options.DefaultCulture = "en-US");
});
```

## Theme defaults and persistence

- **Defaults:** `DefaultTheme` is `MonicaThemeKind.Default` (Precision palette), `DefaultDarkMode` is `false`, `DefaultNavigationLayout` is `ShellNavigationLayout.Sidebar`, and `ShowLanguageSwitcher` is `true`.
- **Browser preference precedence:** host defaults apply only until a user saves a preference in the Appearance dialog (`mo:theme:data` for theme/mode, `mo:shell:preferences` for layout/collapse via `IBrowserStorage`). Changing a host default does not overwrite saved browser choices.
- **Built-in themes:** includes `Default`, `Grove` (warm stone + serif display), `MudBlazor`, `HermesTeal`, `VibeUsageMatrix`, `MaterialDesign3`, `FluentDesign`, `Fresh`, `MacaronSweetheart`, `InkLandscape`, `ZenInk`, and `ComicBurst`, all supporting light and dark modes with offline bundled fonts (assets live under `src/UI/Monica.UI/wwwroot/fonts/`; CJK themes ship GB2312 subsets of their fonts, and the serif themes share a ~2.7 MiB variable Noto Serif SC subset loaded on demand).
- **Bundled fonts:** Monica ships only OFL fonts, each with its license text under `wwwroot/fonts/licenses/` and its pinned source in `font-provenance.json`. `HermesTeal` sets body text in a renamed Mona Sans derivative (`MoHermesBody`) and headings, badges, and table headers in Oswald (`MoHermesDisplay`).
- **Markdown code highlighting:** the native renderer uses CSS syntax tokens (`--mo-code-*`) from the shared Markdown stylesheets. Custom themes inherit palette-based defaults; override these tokens under both theme root and wrapper selectors when a distinct syntax palette is needed. Use `$monica-ui-development` (`references/theme-css-guide.md`) for theme authoring.

## Localization setup

- Localization defaults to `zh-CN` and supports `zh-CN` and `en-US` via `ModuleLocalizationOption.DefaultCulture` and `SupportedCultures`. Web culture persists in the localization cookie; switching languages reloads the page.
- `ShowLanguageSwitcher` only controls toolbar visibility, not which resources are registered.
- Custom UI modules register resource markers in `Describe(...)` and bind pages with `RegisterLocalizedPage<TPage, TResource>(...)`; see [shell and access](shell-and-access.md) and `$monica-ui-localization`.

## Styling boundaries for consumers

- Prefer `--mud-palette-*` and `--mo-color-*` CSS variables (`src/UI/Monica.UI/wwwroot/css/mo-theme-main.css`) so custom pages stay readable across all built-in themes.
- Full-window navigation drawers outside `MudLayout` use `Class="mo-viewport-drawer"`; modal evidence inspectors use `MoSideSheet` (`$monica-ui-components`, `references/visual-components.md#modal-evidence-side-sheets`).
- For custom theme authoring, CSS isolation, scrollbar contracts, and portal/overflow audits, use `$monica-ui-development` (`references/theme-css-guide.md`) and `$monica-ui-audit` (`references/layout-and-scrolling.md#p2--broken-layout-containment-sizing-or-scroll-ownership`).
