using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Identifies a Shell-owned HTTP redirect; null denotes the dynamic root-to-home mapping.</summary>
internal sealed record ShellRouteRedirect(string? Target);

/// <summary>Resolves Shell home and recovery destinations for the current user.</summary>
public sealed class ShellHomeResolver(
    IOptions<ModuleShellUIOption> options,
    IPageCatalog catalog,
    PageAccessEvaluator access,
    IEnumerable<EndpointDataSource> endpointSources)
{
    /// <summary>Returns the brand's home href, independent of the active route, or null when the host has no home.</summary>
    internal Task<string?> ResolveHomeHrefAsync(CancellationToken cancellationToken = default)
        => ResolvePreferredHrefAsync(excluded: null, cancellationToken);

    /// <summary>Returns a local destination other than the excluded route, or null when none is available.</summary>
    /// <remarks>Prefers the Shell home and falls back to the first authorized concrete navigation entry.</remarks>
    public async Task<string?> ResolveHrefAsync(string? excludeCurrentRoute = null, CancellationToken cancellationToken = default)
    {
        var excluded = Normalize(excludeCurrentRoute);
        if (await ResolvePreferredHrefAsync(excluded, cancellationToken) is { } href)
            return href;

        var items = catalog.GetNavItems().ToLookup(item => item.CategoryId);
        foreach (var category in OrderedCategories(null))
        {
            foreach (var item in items[category.Id].OrderBy(item => item.Order).ThenBy(item => item.Href, StringComparer.OrdinalIgnoreCase))
            {
                var itemHref = "/" + item.Href;
                if (!item.Href.Contains('{') && !IsExcluded(itemHref, excluded) && (await access.EvaluateRouteAsync(item.Page.ComponentType, cancellationToken)).Status == PageAccessStatus.Allowed)
                    return itemHref;
            }
        }
        return null;
    }

    private async Task<string?> ResolvePreferredHrefAsync(string? excluded, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var configured = Normalize(options.Value.HomeRoute);
        if (configured is not null && !IsExcluded(configured, excluded))
            return configured;

        foreach (var page in catalog.GetRegisteredPages()
                     .Where(page => page.HomePriority.HasValue && !page.Route.Contains('{'))
                     .OrderBy(page => page.HomePriority))
        {
            var href = "/" + page.Route;
            if (!IsExcluded(href, excluded) && (await access.EvaluateRouteAsync(page.ComponentType, cancellationToken)).Status == PageAccessStatus.Allowed)
                return href;
        }

        if (!IsExcluded("/", excluded))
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

                // An opted-in root endpoint resolves a destination with root excluded.
                var target = redirect.Target is null ? await ResolveHrefAsync("/", cancellationToken) : Normalize(redirect.Target);
                if (target is not null && target != "/" && !IsExcluded(target, excluded))
                    return "/";
            }
        }
        return null;
    }

    private bool IsExcluded(string href, string? excluded) =>
        string.Equals(href, excluded, StringComparison.OrdinalIgnoreCase) ||
        (excluded is not null && catalog.GetRegisteredPages().Any(page =>
            string.Equals("/" + page.Route, href, StringComparison.OrdinalIgnoreCase) &&
            catalog.GetRegisteredPages().Any(alias => alias.ComponentType == page.ComponentType &&
                Matches(alias.Route, excluded.Trim('/')))));

    private IEnumerable<NavigationCategoryDefinition> OrderedCategories(NavigationCategoryId? parent)
    {
        foreach (var category in catalog.GetNavigationCategories().Where(category => category.ParentId == parent)
                     .OrderBy(category => category.Order).ThenBy(category => category.Id.Value, StringComparer.Ordinal))
        {
            yield return category;
            foreach (var child in OrderedCategories(category.Id))
                yield return child;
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
