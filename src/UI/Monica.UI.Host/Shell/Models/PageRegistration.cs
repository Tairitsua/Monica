namespace Monica.UI.Shell.Models;

/// <summary>Declares one Console component and its optional navigation destinations at startup.</summary>
public sealed record PageRegistration
{
    /// <summary>Page title and default label for its navigation entries.</summary>
    public required UIRegistryText Title { get; init; }

    /// <summary>Optional page description inherited by navigation entries.</summary>
    public UIRegistryText? Description { get; init; }

    /// <summary>Concrete Razor route used by default. Inferred only when exactly one route is concrete.</summary>
    public string? PrimaryRoute { get; init; }

    /// <summary>All listed permissions must be granted without a resource. Empty by default.</summary>
    public IReadOnlyList<string> RequiredPermissions { get; init; } = [];

    /// <summary>Concrete destinations to publish. An empty list enables routing without a menu entry.</summary>
    public IReadOnlyList<PageNavigationRegistration> Navigation { get; init; } = [];

    /// <summary>Whether to hide Shell navigation initially. Defaults to false.</summary>
    public bool DefaultFocusMode { get; init; }

    /// <summary>Overrides the contribution's shared focus scope. Host pages otherwise use their primary route or type.</summary>
    public string? FocusScope { get; init; }

    /// <summary>Lower priorities win among authorized home pages. Null opts out. Requires a primary route.</summary>
    public int? HomePriority { get; init; }

    internal Type? OwnerModuleType { get; init; }
}

/// <summary>Declares a single menu entry for a registered component.</summary>
/// <param name="CategoryId">A built-in category or one registered before startup completes.</param>
/// <param name="Icon">Optional icon identifier.</param>
/// <param name="Order">Sort order within the category. Lower values appear first.</param>
public sealed record PageNavigationRegistration(NavigationCategoryId CategoryId, string? Icon = null, int Order = 0)
{
    /// <summary>Concrete route declared by the component. Defaults to its primary route.</summary>
    public string? Route { get; init; }

    /// <summary>Overrides the page title for this entry.</summary>
    public UIRegistryText? Title { get; init; }

    /// <summary>Overrides the page description for this entry.</summary>
    public UIRegistryText? Description { get; init; }
}
