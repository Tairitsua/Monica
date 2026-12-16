using Monica.UI.Icons;
using Monica.UI.Localization;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

internal static class ConsoleCategories
{
    internal static void Register(INavigationRegistryBuilder navigation)
    {
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Intelligence, "NavBar:Categories:Intelligence", 100, MoIcons.Sparkle,
            "NavBar:CategoryDescriptions:Intelligence");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Platform, "NavBar:Categories:Platform", 200, MoIcons.Cube,
            "NavBar:CategoryDescriptions:Platform");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.AI, "NavBar:Categories:AI", 10, MoIcons.Sparkle,
            "NavBar:CategoryDescriptions:AI", BuiltInNavigationCategoryIds.Intelligence);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.KnowledgeRetrieval, "NavBar:Categories:KnowledgeRetrieval", 20, MoIcons.BookSearch,
            "NavBar:CategoryDescriptions:KnowledgeRetrieval", BuiltInNavigationCategoryIds.Intelligence);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Documentation, "NavBar:Categories:Documentation", 500, MoIcons.Book,
            "NavBar:CategoryDescriptions:Documentation");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Configuration, "NavBar:Categories:Configuration", 20, MoIcons.Sliders,
            "NavBar:CategoryDescriptions:Configuration", BuiltInNavigationCategoryIds.Platform);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Infrastructure, "NavBar:Categories:Infrastructure", 400, MoIcons.Server,
            "NavBar:CategoryDescriptions:Infrastructure");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Module, "NavBar:Categories:Module", 10, MoIcons.Cube,
            "NavBar:CategoryDescriptions:Module", BuiltInNavigationCategoryIds.Platform);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.TaskScheduling, "NavBar:Categories:TaskScheduling", 20, MoIcons.CalendarCheck,
            "NavBar:CategoryDescriptions:TaskScheduling", BuiltInNavigationCategoryIds.Monitor);
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Monitor, "NavBar:Categories:Monitor", 300, MoIcons.Pulse,
            "NavBar:CategoryDescriptions:Monitor");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Debug, "NavBar:Categories:Debug", 600, MoIcons.Bug,
            "NavBar:CategoryDescriptions:Debug");
        AddBuiltInCategory(BuiltInNavigationCategoryIds.Uncategorized, "NavBar:Categories:Uncategorized", 1_000, MoIcons.Folder,
            "NavBar:CategoryDescriptions:Uncategorized");

        void AddBuiltInCategory(NavigationCategoryId id, string displayNameKey, int order, string icon,
            string descriptionKey, NavigationCategoryId? parentId = null)
            => navigation.RegisterLocalizedCategory<SharedResource>(
                id.Value, displayNameKey, order, parentId, icon, descriptionKey);
    }
}
