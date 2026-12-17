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
        Type componentType,
        PageRegistration registration,
        IReadOnlyList<string> routeTemplates,
        string? primaryRoute,
        IReadOnlyList<string> requiredPermissions)
    {
        ComponentType = componentType;
        OwnerModuleType = registration.OwnerModuleType;
        RouteTemplates = routeTemplates;
        PrimaryRoute = primaryRoute;
        Href = primaryRoute is null ? null : "/" + primaryRoute;
        DisplayName = registration.Title;
        Description = registration.Description;
        RequiredPermissions = requiredPermissions;
        DefaultFocusMode = registration.DefaultFocusMode;
        FocusScope = NormalizeFocusScope(registration.FocusScope) ?? primaryRoute ?? componentType.FullName ?? componentType.Name;
        HomePriority = registration.HomePriority;
    }

    /// <summary>Unique component identity shared by all its Razor routes.</summary>
    public Type ComponentType { get; }

    /// <summary>Module that contributed the page, or null for host-level registrations.</summary>
    public Type? OwnerModuleType { get; }

    /// <summary>All declared Razor templates without surrounding slashes, including parameterized routes.</summary>
    public IReadOnlyList<string> RouteTemplates { get; }

    /// <summary>Normalized concrete default destination, or null when none was selected.</summary>
    public string? PrimaryRoute { get; }

    /// <summary>Primary route with a leading slash, or null for a page without a default destination.</summary>
    public string? Href { get; }

    /// <summary>Default title shared by this page's destinations.</summary>
    public UIRegistryText DisplayName { get; }

    /// <summary>Optional description shared by this page's destinations.</summary>
    public UIRegistryText? Description { get; }

    /// <summary>Distinct permissions required together for every route and navigation entry.</summary>
    public IReadOnlyList<string> RequiredPermissions { get; }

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
    internal NavigationItem(PageDefinition page, string route, PageNavigationRegistration entry)
    {
        Page = page;
        Route = route;
        Href = "/" + route;
        DisplayName = entry.Title ?? page.DisplayName;
        Description = entry.Description ?? page.Description;
        Icon = entry.Icon;
        CategoryId = entry.CategoryId;
        Order = entry.Order;
    }

    /// <summary>Component and access requirements shared by all its destinations.</summary>
    public PageDefinition Page { get; }

    /// <summary>Concrete route without surrounding slashes.</summary>
    public string Route { get; }

    /// <summary>Concrete route with a leading slash.</summary>
    public string Href { get; }

    /// <summary>Entry label, inherited from the page unless overridden.</summary>
    public UIRegistryText DisplayName { get; }

    /// <summary>Entry description, inherited from the page unless overridden.</summary>
    public UIRegistryText? Description { get; }

    /// <summary>Optional icon identifier shown by the Shell.</summary>
    public string? Icon { get; }

    /// <summary>Stable category identity used to group this entry.</summary>
    public NavigationCategoryId CategoryId { get; }

    /// <summary>Navigation sort order within the category.</summary>
    public int Order { get; }

    /// <summary>Resolves the effective navigation label through the host catalog.</summary>
    public string ResolveText(ILocalizationCatalog localizationCatalog) => DisplayName.Resolve(localizationCatalog);

    /// <summary>Resolves the effective navigation description through the host catalog.</summary>
    public string? ResolveDescription(ILocalizationCatalog localizationCatalog) => Description?.Resolve(localizationCatalog);
}
