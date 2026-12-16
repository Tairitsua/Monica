using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Theming;

namespace Monica.UI.Shell.State;

/// <summary>
/// Holds one Console circuit's appearance. The document host restores preferences and reports
/// system changes. Reading theme state never triggers interop or allocates a palette.
/// </summary>
public class ThemeState(IOptions<ModuleUIConsoleOption> options) : IThemeState
{
    private bool _systemDarkMode = options.Value.DefaultDarkMode;

    /// <inheritdoc />
    public ThemePreference Preference { get; private set; } =
        new ThemePreference(options.Value.DefaultTheme, options.Value.DefaultDarkMode).Normalize();

    /// <inheritdoc />
    public event Action? OnThemeChanged;

    // A media query change repaints the document without rewriting the user's preference.
    internal event Action? PreferenceChanged;

    /// <inheritdoc />
    public bool IsDarkMode
    {
        get => Preference.IsDarkMode ?? _systemDarkMode;
        set => SetTheme(CurrentThemeKind, value);
    }

    /// <inheritdoc />
    public MonicaThemeKind CurrentThemeKind
    {
        get => Preference.ThemeKind;
        set => SetTheme(value, Preference.IsDarkMode);
    }

    /// <inheritdoc />
    public void SetTheme(MonicaThemeKind themeKind, bool? isDarkMode)
    {
        var preference = new ThemePreference(themeKind, isDarkMode).Normalize();
        if (Preference == preference)
            return;

        Preference = preference;
        PreferenceChanged?.Invoke();
        OnThemeChanged?.Invoke();
    }

    internal bool SystemDarkMode => _systemDarkMode;

    internal void SetSystemDarkMode(bool dark)
    {
        if (_systemDarkMode == dark)
            return;

        _systemDarkMode = dark;
        if (Preference.IsDarkMode is null)
            OnThemeChanged?.Invoke();
    }

    /// <inheritdoc />
    public void ToggleTheme() => IsDarkMode = !IsDarkMode;

    /// <inheritdoc />
    public string GetThemeCssClass() => $"mo-theme-{GetThemeDataAttribute()}";

    /// <inheritdoc />
    public string GetThemeDataAttribute() => CurrentThemeKind.ToDataAttribute(IsDarkMode);
}
