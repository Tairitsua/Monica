using Microsoft.Extensions.Localization;
using Monica.Core.Localization.Abstractions;
using Monica.UI.Icons;
using Monica.UI.Localization;
using Monica.UI.Authorization;
using Monica.UI.Routing;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Builds a localized search snapshot from the current circuit's authorized navigation.</summary>
internal sealed class NavigationSearchCatalog(
    IPageCatalog pageCatalog,
    IPageAccess pageAccess,
    ILocalizationCatalog localizationCatalog,
    IStringLocalizer<NavigationSearchResource> localizer)
{
    /// <summary>Evaluates access before resolving labels or descriptions; route templates are not searchable destinations.</summary>
    internal async Task<IReadOnlyList<NavigationSearchEntry>> CreateEntriesAsync(CancellationToken cancellationToken)
    {
        var authorizedItems = await pageAccess.GetAuthorizedNavigationAsync(cancellationToken);
        var roots = NavigationTreeBuilder.Build(
            pageCatalog.GetNavigationCategories(), authorizedItems, localizationCatalog);
        var entries = new List<NavigationSearchEntry>();
        foreach (var root in roots)
        {
            AddGroup(root, root, root.DisplayName);
        }

        return entries.AsReadOnly();

        void AddGroup(NavigationGroup group, NavigationGroup root, string breadcrumb)
        {
            foreach (var item in group.Items)
            {
                var title = item.ResolveText(localizationCatalog);
                var description = item.ResolveDescription(localizationCatalog)
                    ?? group.Description ?? root.Description
                    ?? localizer["Search:FallbackDescription", title, breadcrumb].Value;
                entries.Add(new NavigationSearchEntry(
                    item,
                    title,
                    description,
                    breadcrumb,
                    root.DisplayName,
                    item.Icon ?? root.Icon ?? MoIcons.Folder,
                    root.Id,
                    root.Icon ?? MoIcons.Shapes));
            }

            foreach (var child in group.Children)
            {
                AddGroup(child, root, $"{breadcrumb} / {child.DisplayName}");
            }
        }
    }
}
