using Monica.Core.Localization.Abstractions;

namespace Monica.UI.Shell.Models;

/// <summary>
/// Describes a page contributed to the Monica UI shell.
/// </summary>
public sealed class PageDefinition
{
    /// <summary>Normalizes a module's focus scope using the same rules as an individual page.</summary>
    public static string? NormalizeFocusScope(string? focusScope)
    {
        if (focusScope is null)
        {
            return null;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(focusScope);
        var normalized = focusScope.Trim().Trim('/');
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Focus scope cannot consist only of slashes.", nameof(focusScope));
        }

        return normalized;
    }

    internal PageDefinition(
        string route,
        Type componentType,
        UIRegistryText displayName,
        string? requiredPermission,
        UIRegistryText? description = null,
        bool defaultFocusMode = false,
        string? focusScope = null,
        int? homePriority = null)
    {
        Route = route;
        ComponentType = componentType;
        DisplayName = displayName;
        RequiredPermission = requiredPermission;
        Description = description;
        DefaultFocusMode = defaultFocusMode;
        FocusScope = string.IsNullOrWhiteSpace(focusScope) ? route : focusScope;
        HomePriority = homePriority;
    }

    /// <summary>
    /// Gets the normalized route without leading or trailing slashes.
    /// </summary>
    public string Route { get; }

    /// <summary>
    /// Gets the Blazor component rendered for <see cref="Route"/>.
    /// </summary>
    public Type ComponentType { get; }

    /// <summary>
    /// Gets the display text and its optional localization metadata.
    /// </summary>
    public UIRegistryText DisplayName { get; }

    /// <summary>
    /// Gets the optional literal or resource-backed explanation of this page's purpose.
    /// </summary>
    public UIRegistryText? Description { get; }

    /// <summary>
    /// Gets the optional permission name that controls both navigation visibility and direct page access.
    /// </summary>
    public string? RequiredPermission { get; }

    /// <summary>Gets whether the page initially hides Shell navigation. Defaults to false.</summary>
    public bool DefaultFocusMode { get; }

    /// <summary>
    /// Gets the normalized focus-mode scope shared by pages belonging to the same UI module or workspace.
    /// </summary>
    public string FocusScope { get; }

    /// <summary>
    /// Gets the default home priority for an authorized, concrete route. Lower numbers win;
    /// the default <see langword="null"/> excludes the page from automatic home selection.
    /// </summary>
    public int? HomePriority { get; }

    /// <summary>
    /// Resolves the page display name through the specified host localization catalog.
    /// </summary>
    /// <param name="localizationCatalog">The localization catalog owned by the current host.</param>
    /// <returns>The localized value, or the registered fallback when no localized value exists.</returns>
    public string ResolveDisplayName(ILocalizationCatalog localizationCatalog)
    {
        return DisplayName.Resolve(localizationCatalog);
    }

    /// <summary>
    /// Resolves the optional page description through the specified host localization catalog.
    /// </summary>
    /// <param name="localizationCatalog">The localization catalog owned by the current host.</param>
    /// <returns>The localized description or registered fallback, or null when none was registered.</returns>
    public string? ResolveDescription(ILocalizationCatalog localizationCatalog)
    {
        ArgumentNullException.ThrowIfNull(localizationCatalog);
        return Description?.Resolve(localizationCatalog);
    }

}

/// <summary>
/// Describes one navigation entry contributed to the Monica UI shell.
/// </summary>
public sealed class NavigationItem
{
    internal NavigationItem(
        PageDefinition page,
        string? icon,
        NavigationCategoryId categoryId,
        int order)
    {
        Page = page;
        Text = page.DisplayName;
        Href = page.Route;
        Icon = icon;
        CategoryId = categoryId;
        Order = order;
    }

    /// <summary>
    /// Gets the page represented by this navigation entry, including its access-policy metadata.
    /// </summary>
    public PageDefinition Page { get; }

    /// <summary>
    /// Gets the label text and its optional localization metadata.
    /// </summary>
    public UIRegistryText Text { get; }

    /// <summary>
    /// Gets the target route or URI.
    /// </summary>
    public string Href { get; }

    /// <summary>
    /// Gets the optional icon identifier shown by the shell.
    /// </summary>
    public string? Icon { get; }

    /// <summary>
    /// Gets the stable category identity used to group this navigation entry.
    /// </summary>
    public NavigationCategoryId CategoryId { get; }

    /// <summary>
    /// Gets the navigation sort order.
    /// </summary>
    public int Order { get; }

    /// <summary>
    /// Resolves the navigation label through the specified host localization catalog.
    /// </summary>
    /// <param name="localizationCatalog">The localization catalog owned by the current host.</param>
    /// <returns>The localized label, or the registered fallback when no localized value exists.</returns>
    public string ResolveText(ILocalizationCatalog localizationCatalog)
    {
        return Text.Resolve(localizationCatalog);
    }

}
