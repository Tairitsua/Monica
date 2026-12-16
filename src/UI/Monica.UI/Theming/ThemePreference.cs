using System.Text.Json.Serialization;
using Monica.UI.Shell.Support;

namespace Monica.UI.Theming;

/// <summary>The sole persisted Console appearance preference.</summary>
/// <param name="ThemeKind">Numeric built-in theme identity, independent of localized display names.</param>
/// <param name="IsDarkMode">
/// <see langword="true"/> for dark, <see langword="false"/> for light, or <see langword="null"/>
/// to follow the system. The effective browser mode is never persisted in place of this choice.
/// </param>
/// <remarks>
/// Both camelCase JSON properties are required. Missing or unreadable JSON falls back to host defaults.
/// </remarks>
public sealed record ThemePreference(
    [property: JsonRequired] MonicaThemeKind ThemeKind,
    [property: JsonRequired] bool? IsDarkMode)
{
    /// <summary>Unprefixed key passed to <see cref="IBrowserStorage"/>.</summary>
    public const string StorageKey = "theme:data";

    /// <summary>Actual browser key used by the synchronous Console startup script.</summary>
    public static string BrowserStorageKey => BrowserStorageKeys.GetPrefixedKey(StorageKey);

    /// <summary>Resolves unknown identities to <see cref="MonicaThemeKind.Default"/> while retaining mode.</summary>
    public ThemePreference Normalize() => Enum.IsDefined(ThemeKind)
        ? this
        : new ThemePreference(MonicaThemeKind.Default, IsDarkMode);
}
