# Theme and language in the shell

Configure host defaults for theme, color mode, shell layout, and localization inside `builder.AddMonica(...)` (and complete the Web host with `app.UseMonica()` and `app.MapMonica()`):

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.UI.Shell.Models;
using Monica.UI.Theming;

builder.AddMonica(monica =>
{
    monica.AddUIConsole(options =>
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

- Defaults are `MonicaThemeKind.Default` (Precision), `DefaultDarkMode = false`, `ShellNavigationLayout.Sidebar` and `ShowLanguageSwitcher = true`.
- Appearance stages theme, mode and layout until Apply. Saved preferences take precedence over host defaults. Use `IThemeState.SetTheme(MonicaThemeKind.Grove, null)` to follow the system. Pass `true` or `false` for explicit dark or light mode. The effective mode is `IThemeState.IsDarkMode`. Layout and collapse persist separately in `mo:shell:preferences`.
- Built-in identities are `Default`, `Classic`, `HermesTeal`, `VibeUsageMatrix`, `MaterialDesign3`, `FluentDesign`, `Fresh`, `MacaronSweetheart`, `InkLandscape`, `ZenInk`, `ComicBurst` and `Grove`. Classic retains the original Material palette at numeric identity 1. All support light and dark modes.
- **Bundled fonts:** Monica ships only OFL fonts, each with its license text under `wwwroot/fonts/licenses/` and its pinned source in `font-provenance.json`. `HermesTeal` sets body text in a renamed Mona Sans derivative (`MoHermesBody`) and headings, badges, and table headers in Oswald (`MoHermesDisplay`).
- The Console head renders `ThemeStartup` before stylesheets to choose the initial appearance from `mo:theme:data`. The interactive root owns one `ThemeProviderHost`. Missing or unreadable storage uses host defaults. Use `ThemePreference.StorageKey` with `IBrowserStorage` for programmatic access.

## Localization setup

- Localization defaults to `zh-CN` and supports `zh-CN` and `en-US` via `ModuleLocalizationOption.DefaultCulture` and `SupportedCultures`. Web culture persists in the localization cookie; switching languages reloads the page.
- `ShowLanguageSwitcher` only controls toolbar visibility, not which resources are registered.
- Custom UI modules register resource markers in `Describe(...)` and set page and navigation text using `UIRegistryText.Localized<TResource>(key)`. See [shell and access](shell-and-access.md#contribute-module-navigation-and-routes) and `$monica-ui-localization`.

## Styling boundaries for consumers

- Use the native `--mo-color-*` roles in Console components. Product documents own their palette and typography independently.
- Set technical text in `var(--mo-font-family-mono)`. Console lets the browser request the active theme's local fonts as needed. Avoid adding document-wide preloads for diagnostic values that may be absent.
- Use `MoSideSheet` for modal evidence inspectors. The shell layout owns its navigation drawer.
- For custom theme authoring, CSS isolation, scrollbar contracts, and portal/overflow audits, use `$monica-ui-development` (`references/theme-css-guide.md`) and `$monica-ui-audit` (`references/layout-and-scrolling.md#p2--broken-layout-containment-sizing-or-scroll-ownership`).
