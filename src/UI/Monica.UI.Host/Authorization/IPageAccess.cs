using Microsoft.AspNetCore.Components;
using Monica.UI.Routing;

namespace Monica.UI.Authorization;

/// <summary>Separates unavailable routes from login and permission failures.</summary>
public enum PageAccessStatus { Allowed, NotFound, Unauthenticated, Forbidden }

/// <summary>Setup diagnostics may be displayed only in Development.</summary>
public readonly record struct PageAccessResult(PageAccessStatus Status, bool IsUnconfigured = false, string? Permission = null);

/// <summary>
/// Checks the current circuit principal against registered pages. AddUIHost registers one service per scope.
/// Re-evaluate on selection and before rendering a matched route. Decisions are never cached across calls.
/// </summary>
public interface IPageAccess
{
    /// <summary>Checks component policy and all catalog permissions without a route resource.</summary>
    Task<PageAccessResult> EvaluatePageAsync(Type pageComponentType, CancellationToken cancellationToken = default);

    /// <summary>Checks a matched page with route data for resource-aware policies before rendering.</summary>
    /// <remarks>AllowAnonymous bypasses attribute and fallback policies only. Catalog permissions still apply.</remarks>
    Task<PageAccessResult> EvaluateRouteAsync(RouteData route, CancellationToken cancellationToken = default);

    /// <summary>Returns visible navigation entries in catalog order, checking each component once per call.</summary>
    Task<IReadOnlyList<NavigationItem>> GetAuthorizedNavigationAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks an optional destination by exact registered template. Missing templates return false.</summary>
    /// <remarks>Use a typed check for known components. This lookup never matches parameter values.</remarks>
    Task<bool> IsRegisteredRouteAuthorizedAsync(string routeTemplate, CancellationToken cancellationToken = default);
}

/// <summary>Convenience checks for known destinations without a matched route resource.</summary>
public static class PageAccessExtensions
{
    /// <summary>Checks a known component using the current caller.</summary>
    public static async Task<bool> IsAuthorizedAsync<TPage>(this IPageAccess access,
        CancellationToken cancellationToken = default) where TPage : IComponent
        => (await access.EvaluatePageAsync(typeof(TPage), cancellationToken)).Status == PageAccessStatus.Allowed;

    /// <summary>Checks a registered page before starting protected work.</summary>
    public static async Task<bool> IsAuthorizedAsync(this IPageAccess access, PageDefinition page,
        CancellationToken cancellationToken = default)
        => (await access.EvaluatePageAsync(page.ComponentType, cancellationToken)).Status == PageAccessStatus.Allowed;

    /// <summary>Checks whether a navigation item may be displayed.</summary>
    public static Task<bool> IsAuthorizedAsync(this IPageAccess access, NavigationItem navigationItem,
        CancellationToken cancellationToken = default)
        => access.IsAuthorizedAsync(navigationItem.Page, cancellationToken);
}
