using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Separates unavailable routes from login and permission failures.</summary>
public enum PageAccessStatus { Allowed, NotFound, Unauthenticated, Forbidden }

/// <summary>Setup diagnostics may be displayed only in Development.</summary>
public readonly record struct PageAccessResult(PageAccessStatus Status, bool IsUnconfigured = false, string? Permission = null);

/// <summary>Evaluates navigation and direct page access against the live scoped principal.</summary>
public sealed class PageAccessEvaluator(
    IPageCatalog pageCatalog,
    IPermissionAuthorizer authorizer,
    IAuthorizationPolicyProvider policies,
    IAuthorizationService authorization,
    ICallerPrincipalResolver caller)
{
    /// <summary>Checks component policy and all catalog permissions without a route resource.</summary>
    public Task<PageAccessResult> EvaluatePageAsync(Type pageComponentType, CancellationToken cancellationToken = default)
        => EvaluateAsync(pageComponentType, null, cancellationToken);

    /// <summary>Checks a matched page before rendering, supplying its route data to resource-aware policies.</summary>
    /// <remarks>AllowAnonymous bypasses attribute and fallback policies only. Catalog permissions still apply.</remarks>
    public Task<PageAccessResult> EvaluateRouteAsync(RouteData route, CancellationToken cancellationToken = default)
        => EvaluateAsync(route.PageType, route, cancellationToken);

    private async Task<PageAccessResult> EvaluateAsync(Type pageComponentType, RouteData? route, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!pageCatalog.IsComponentEnabled(pageComponentType)) return new(PageAccessStatus.NotFound);
        var admission = await CheckPolicyAsync(pageComponentType, route, cancellationToken);
        if (admission != PageAccessStatus.Allowed) return new(admission);

        var permissions = pageCatalog.GetRequiredPermissions(pageComponentType);
        PageAccessResult result = new(PageAccessStatus.Allowed);
        foreach (var permission in permissions)
        {
            var access = await EvaluateAsync(permission, cancellationToken);
            if (access.Status == PageAccessStatus.Allowed) continue;
            if (!access.IsUnconfigured) return access;
            result = access;
        }
        return result;
    }

    /// <summary>Returns the current caller's authorized navigation entries in catalog order.</summary>
    /// <remarks>
    /// Each component is checked once per call, including when several entries share its permission contract.
    /// Decisions are local to this read. Recheck access on selection and use matched route data before rendering.
    /// </remarks>
    public async Task<IReadOnlyList<NavigationItem>> GetAuthorizedNavigationAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var decisions = new Dictionary<Type, bool>();
        var visible = new List<NavigationItem>();
        foreach (var item in pageCatalog.GetNavItems())
        {
            var component = item.Page.ComponentType;
            if (!decisions.TryGetValue(component, out var allowed))
            {
                allowed = await IsAuthorizedAsync(item.Page, cancellationToken);
                decisions.Add(component, allowed);
            }

            if (allowed) visible.Add(item);
        }

        return visible;
    }

    /// <summary>Checks a known component without a route resource, using the current caller.</summary>
    public async Task<bool> IsAuthorizedAsync<TPage>(CancellationToken cancellationToken = default) where TPage : IComponent
        => (await EvaluatePageAsync(typeof(TPage), cancellationToken)).Status == PageAccessStatus.Allowed;

    /// <summary>Checks an optional destination by exact registered Razor template. Missing templates return false.</summary>
    /// <remarks>Use the typed check for known components. This lookup never matches parameter values.</remarks>
    public Task<bool> IsRegisteredRouteAuthorizedAsync(string routeTemplate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return pageCatalog.TryGetRegisteredPage(routeTemplate, out var page)
            ? IsAuthorizedAsync(page, cancellationToken)
            : Task.FromResult(false);
    }

    /// <summary>Checks a registered page before starting protected work.</summary>
    public async Task<bool> IsAuthorizedAsync(PageDefinition page, CancellationToken cancellationToken = default)
        => (await EvaluatePageAsync(page.ComponentType, cancellationToken)).Status == PageAccessStatus.Allowed;

    /// <summary>Checks whether a navigation item may be displayed.</summary>
    public Task<bool> IsAuthorizedAsync(NavigationItem navigationItem, CancellationToken cancellationToken = default)
        => IsAuthorizedAsync(navigationItem.Page, cancellationToken);

    private async Task<PageAccessStatus> CheckPolicyAsync(Type page, RouteData? route, CancellationToken ct)
    {
        try
        {
            var data = PageAuthorizationMetadata.For(page);
            if (data.AllowsAnonymous) return PageAccessStatus.Allowed;

            var policy = data.Authorize.Length == 0
                ? await policies.GetFallbackPolicyAsync()
                : await AuthorizationPolicy.CombineAsync(policies, data.Authorize);
            ct.ThrowIfCancellationRequested();
            if (policy is null && data.Requirements.Length == 0) return PageAccessStatus.Allowed;
            // A circuit has a single authenticated caller. It cannot run HTTP authentication schemes.
            if (policy is { AuthenticationSchemes.Count: > 0 }) return PageAccessStatus.Forbidden;

            var principal = await caller.GetPrincipalAsync(ct);
            IReadOnlyList<IAuthorizationRequirement> requirements = policy?.Requirements ?? [];
            if (data.Requirements.Length != 0)
            {
                // All handlers must see the same requirement instances as the decision context.
                requirements = [.. requirements, .. data.Requirements.SelectMany(source => source.GetRequirements())];
            }
            var decision = await authorization.AuthorizeAsync(principal, route, requirements);
            ct.ThrowIfCancellationRequested();
            if (decision.Succeeded) return PageAccessStatus.Allowed;
            return principal.Identities.Any(identity => identity.IsAuthenticated)
                ? PageAccessStatus.Forbidden
                : PageAccessStatus.Unauthenticated;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // A missing policy or failed handler must not instantiate a protected page.
            return PageAccessStatus.Forbidden;
        }
    }

    private async Task<PageAccessResult> EvaluateAsync(string permission, CancellationToken ct)
    {
        try
        {
            var decision = await authorizer.AuthorizeAsync(permission, ct: ct);
            if (decision.IsAllowed) return new(PageAccessStatus.Allowed);
            return new(decision.FailureKind == PermissionFailureKind.Unauthenticated
                ? PageAccessStatus.Unauthenticated : PageAccessStatus.Forbidden, decision.ReasonCode == "Unconfigured", permission);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // A failed check must not instantiate a protected component or expose provider details.
            return new(PageAccessStatus.Forbidden);
        }
    }
}
