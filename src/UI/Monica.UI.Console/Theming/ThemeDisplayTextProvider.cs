using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.UI.Localization;

namespace Monica.UI.Theming;

/// <summary>Localizes the built-in Console themes without instantiating their palettes.</summary>
public static class ThemeDisplayTextProvider
{
    /// <summary>Returns every built-in theme in stable numeric order.</summary>
    public static IReadOnlyList<(MonicaThemeKind Kind, string DisplayName, string Description)> GetThemeOptions(IStringLocalizer<SharedResource> localizer)
    {
        return Enum.GetValues<MonicaThemeKind>()
            .Select(theme =>
            {
                var displayName = GetLocalizedThemeValue(localizer, theme, "Name", CreateNameFallback(theme));
                var description = GetLocalizedThemeValue(localizer, theme, "Description", string.Empty);
                return (theme, displayName, description);
            })
            .ToArray();
    }

    /// <summary>Summarizes a theme and its selected light, dark or system mode.</summary>
    public static string GetCurrentThemeSummary(
        IStringLocalizer<SharedResource> localizer,
        MonicaThemeKind themeKind,
        bool? isDarkMode)
    {
        var displayName = GetLocalizedThemeValue(localizer, themeKind, "Name", CreateNameFallback(themeKind));
        var mode = isDarkMode switch
        {
            true => localizer["Theme:Dark"],
            false => localizer["Theme:Light"],
            null => localizer["Theme:System"]
        };
        return $"{displayName} - {mode}";
    }

    private static string GetLocalizedThemeValue(
        IStringLocalizer<SharedResource> localizer,
        MonicaThemeKind themeKind,
        string suffix,
        string fallback)
    {
        var key = $"Theme:Options:{themeKind}:{suffix}";
        var localized = localizer[key];
        return localized.ResourceNotFound ? fallback : localized.Value;
    }

    private static string CreateNameFallback(MonicaThemeKind themeKind)
    {
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(themeKind.ToCssToken().Replace('-', ' '));
    }
}
