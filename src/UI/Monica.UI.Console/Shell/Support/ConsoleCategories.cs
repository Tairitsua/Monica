using Monica.UI.Icons;
using Monica.UI.Localization;
using Monica.UI.Routing;

namespace Monica.UI.Shell.Support;

internal static class ConsoleCategories
{
    internal static void Register(INavigationRegistryBuilder navigation)
    {
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Operations, "NavBar:Categories:Operations", 100, MoIcons.Pulse,
            "NavBar:CategoryDescriptions:Operations");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Runtime, "NavBar:Categories:Runtime", 10, MoIcons.Server,
            "NavBar:CategoryDescriptions:Runtime", BuiltInNavigationCategoryIds.Operations);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.TaskScheduling, "NavBar:Categories:TaskScheduling", 20, MoIcons.CalendarCheck,
            "NavBar:CategoryDescriptions:TaskScheduling", BuiltInNavigationCategoryIds.Operations);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Diagnostics, "NavBar:Categories:Diagnostics", 200, MoIcons.Bug,
            "NavBar:CategoryDescriptions:Diagnostics");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Execution, "NavBar:Categories:Execution", 30, MoIcons.Workflow,
            "NavBar:CategoryDescriptions:Execution", BuiltInNavigationCategoryIds.Diagnostics);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Infrastructure, "NavBar:Categories:Infrastructure", 300, MoIcons.Database,
            "NavBar:CategoryDescriptions:Infrastructure");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Platform, "NavBar:Categories:Platform", 400, MoIcons.Cube,
            "NavBar:CategoryDescriptions:Platform");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Module, "NavBar:Categories:Module", 10, MoIcons.Cube,
            "NavBar:CategoryDescriptions:Module", BuiltInNavigationCategoryIds.Platform);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Configuration, "NavBar:Categories:Configuration", 20, MoIcons.Sliders,
            "NavBar:CategoryDescriptions:Configuration", BuiltInNavigationCategoryIds.Platform);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Intelligence, "NavBar:Categories:Intelligence", 500, MoIcons.Sparkle,
            "NavBar:CategoryDescriptions:Intelligence");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.AI, "NavBar:Categories:AI", 10, MoIcons.Sparkle,
            "NavBar:CategoryDescriptions:AI", BuiltInNavigationCategoryIds.Intelligence);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Documentation, "NavBar:Categories:Documentation", 600, MoIcons.Book,
            "NavBar:CategoryDescriptions:Documentation");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Uncategorized, "NavBar:Categories:Uncategorized", 1_000, MoIcons.Folder,
            "NavBar:CategoryDescriptions:Uncategorized");

        void AddBuiltInCategory(NavigationCategoryId id, string displayNameKey, int order, string icon,
            string descriptionKey, NavigationCategoryId? parentId = null)
            => navigation.RegisterLocalizedCategory<SharedResource>(
                id.Value, displayNameKey, order, parentId, icon, descriptionKey);
    }
}
