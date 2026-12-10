using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Pages;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Identifies a Shell-owned HTTP redirect; null denotes the dynamic root-to-home mapping.</summary>
internal sealed record ShellRouteRedirect(string? Target);

/// <summary>Resolves the current user's Shell home without enabling additional modules or inventing a root route.</summary>
public sealed class ShellHomeResolver(
    IOptions<ModuleShellUIOption> options,
    IPageCatalog catalog,
    PageAccessEvaluator access,
    IEnumerable<EndpointDataSource> endpointSources)
{
    /// <summary>Returns an application-root-relative local href, or null when no distinct home is available.</summary>
    public async Task<string?> ResolveHrefAsync(string? excludeCurrentRoute = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var excluded = Normalize(excludeCurrentRoute);
        var configured = Normalize(options.Value.HomeRoute);
        if (configured is not null && !IsExcluded(configured))
            return configured;

        var systemInfo = catalog.GetRegisteredPages().FirstOrDefault(page =>
            page.ComponentType == typeof(UISystemInfoPage) && !IsExcluded("/" + page.Route));
        if (systemInfo is not null && await access.IsRouteAuthorizedAsync(systemInfo.ComponentType, cancellationToken))
            return "/" + systemInfo.Route;

        if (!IsExcluded("/"))
        {
            foreach (var endpoint in endpointSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
            {
                if (endpoint.RoutePattern.PathSegments.Count != 0 ||
                    endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true ||
                    endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is { HttpMethods.Count: > 0 } methods &&
                    !methods.HttpMethods.Contains("GET", StringComparer.OrdinalIgnoreCase))
                    continue;

                if (endpoint.Metadata.GetMetadata<ShellRouteRedirect>() is not { } redirect)
                    return "/";

                // The dynamic endpoint computes the same chain with root excluded, so it cannot recurse.
                var target = redirect.Target is null ? await ResolveHrefAsync("/", cancellationToken) : Normalize(redirect.Target);
                if (target is not null && target != "/" && !IsExcluded(target))
                    return "/";
            }
        }

        var items = catalog.GetNavItems().ToLookup(item => item.CategoryId);
        foreach (var category in OrderedCategories(null))
        {
            foreach (var item in items[category.Id].OrderBy(item => item.Order).ThenBy(item => item.Href, StringComparer.OrdinalIgnoreCase))
            {
                var href = "/" + item.Href;
                if (!item.Href.Contains('{') && !IsExcluded(href) && await access.IsRouteAuthorizedAsync(item.Page.ComponentType, cancellationToken))
                    return href;
            }
        }
        return null;

        bool IsExcluded(string href) =>
            string.Equals(href, excluded, StringComparison.OrdinalIgnoreCase) ||
            (excluded is not null && catalog.GetRegisteredPages().Any(page =>
                string.Equals("/" + page.Route, href, StringComparison.OrdinalIgnoreCase) &&
                catalog.GetRegisteredPages().Any(alias => alias.ComponentType == page.ComponentType &&
                    Matches(alias.Route, excluded.Trim('/')))));

        IEnumerable<NavigationCategoryDefinition> OrderedCategories(NavigationCategoryId? parent)
        {
            foreach (var category in catalog.GetNavigationCategories().Where(category => category.ParentId == parent)
                         .OrderBy(category => category.Order).ThenBy(category => category.Id.Value, StringComparer.Ordinal))
            {
                yield return category;
                foreach (var child in OrderedCategories(category.Id))
                    yield return child;
            }
        }
    }

    internal static string? Normalize(string? route)
    {
        if (string.IsNullOrWhiteSpace(route))
            return null;
        var path = route.Trim().Split('?', '#')[0];
        if (path.StartsWith("~/", StringComparison.Ordinal))
            path = path[1..];
        if (path.Contains(':') || path.Contains('\\') || path.StartsWith("//", StringComparison.Ordinal))
            return null;
        return "/" + path.Trim('/');
    }

    private static bool Matches(string template, string route)
    {
        var segments = template.Split('/');
        var actual = route.Split('/');
        return segments.Length == actual.Length && segments.Zip(actual).All(pair =>
            pair.First.StartsWith('{') || string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase));
    }
}
