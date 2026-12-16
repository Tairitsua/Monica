using Monica.UI.Theming;

namespace Monica.UI.Shell.State;

/// <summary>
/// The current Console circuit's user preference and resolved appearance.
/// Colors are inherited from the document palette, including by overlays and charts.
/// </summary>
public interface IThemeState
{
    /// <summary>
    /// Raised after a preference change or a change to the effective system color mode.
    /// Subscribers should detach when their owner is disposed.
    /// </summary>
    event Action? OnThemeChanged;

    /// <summary>The selected theme and color mode, independent of the current system appearance.</summary>
    ThemePreference Preference { get; }

    /// <summary>Gets the effective mode. Setting a value explicitly leaves system mode.</summary>
    bool IsDarkMode { get; set; }

    /// <summary>Gets or selects a theme without changing the color mode preference.</summary>
    MonicaThemeKind CurrentThemeKind { get; set; }

    /// <summary>Applies one preference and raises at most one notification.</summary>
    /// <param name="themeKind">Built-in identity. Unknown values resolve to the default theme.</param>
    /// <param name="isDarkMode">Explicit dark or light mode, or <see langword="null"/> to follow the system.</param>
    void SetTheme(MonicaThemeKind themeKind, bool? isDarkMode);

    /// <summary>Selects the opposite of the effective color mode explicitly.</summary>
    void ToggleTheme();

    /// <summary>Gets the CSS class applied to the Console document root.</summary>
    string GetThemeCssClass();

    /// <summary>Gets the resolved document <c>data-theme</c> token.</summary>
    string GetThemeDataAttribute();
}
