namespace Monica.UI.Routing;

/// <summary>
/// Stable identifiers for the shared category taxonomy owned by the Monica UI shell.
/// </summary>
public static class BuiltInNavigationCategoryIds
{
    /// <summary>Gets the root category for AI models, conversations and integrations.</summary>
    public static NavigationCategoryId Intelligence { get; } =
        NavigationCategoryId.Create("Monica.Navigation.Intelligence");

    /// <summary>Gets the root category for application composition and configuration.</summary>
    public static NavigationCategoryId Platform { get; } = NavigationCategoryId.Create("Monica.Navigation.Platform");

    /// <summary>Gets the artificial-intelligence capability category under <see cref="Intelligence"/>.</summary>
    public static NavigationCategoryId AI { get; } = NavigationCategoryId.Create("Monica.Navigation.AI");

    /// <summary>Gets the documentation category identifier.</summary>
    public static NavigationCategoryId Documentation { get; } =
        NavigationCategoryId.Create("Monica.Navigation.Documentation");

    /// <summary>Gets the managed-configuration capability category under <see cref="Platform"/>.</summary>
    public static NavigationCategoryId Configuration { get; } =
        NavigationCategoryId.Create("Monica.Navigation.Configuration");

    /// <summary>Gets the category for messaging, storage and coordination.</summary>
    public static NavigationCategoryId Infrastructure { get; } =
        NavigationCategoryId.Create("Monica.Navigation.Infrastructure");

    /// <summary>Gets the module-system capability category under <see cref="Platform"/>.</summary>
    public static NavigationCategoryId Module { get; } = NavigationCategoryId.Create("Monica.Navigation.Module");

    /// <summary>Gets the task-scheduling capability category under <see cref="Operations"/>.</summary>
    public static NavigationCategoryId TaskScheduling { get; } =
        NavigationCategoryId.Create("Monica.Navigation.TaskScheduling");

    /// <summary>Gets the category for the live host, scheduled work, discovery and operator tools.</summary>
    public static NavigationCategoryId Operations { get; } = NavigationCategoryId.Create("Monica.Navigation.Operations");

    /// <summary>Gets the shared runtime workbench under <see cref="Operations"/>.</summary>
    public static NavigationCategoryId Runtime { get; } = NavigationCategoryId.Create("Monica.Navigation.Runtime");

    /// <summary>Gets the category for logs, telemetry and performance investigations.</summary>
    public static NavigationCategoryId Diagnostics { get; } = NavigationCategoryId.Create("Monica.Navigation.Diagnostics");

    /// <summary>Gets the timing and pipeline workbench under <see cref="Diagnostics"/>.</summary>
    public static NavigationCategoryId Execution { get; } = NavigationCategoryId.Create("Monica.Navigation.Execution");

    /// <summary>Gets the fallback category identifier for navigation entries without an explicit category.</summary>
    public static NavigationCategoryId Uncategorized { get; } =
        NavigationCategoryId.Create("Monica.Navigation.Uncategorized");
}
