using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.UI.Routing;

namespace Monica.UI.Authorization;

/// <summary>Evaluates navigation and direct page access against the live scoped principal.</summary>
internal sealed class PageAccessEvaluator(
    IPageCatalog pageCatalog,
    IPermissionAuthorizer authorizer,
    IAuthorizationPolicyProvider policies,
    IAuthorizationService authorization,
    ICallerPrincipalResolver caller,
    ILogger<PageAccessEvaluator> logger) : IPageAccess
{
    public Task<PageAccessResult> EvaluatePageAsync(Type pageComponentType, CancellationToken cancellationToken = default)
        => EvaluateAsync(pageComponentType, null, cancellationToken);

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
            var access = await EvaluatePermissionAsync(pageComponentType, permission, cancellationToken);
            if (access.Status == PageAccessStatus.Allowed) continue;
            if (!access.IsUnconfigured) return access;
            result = access;
        }
        return result;
    }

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
                allowed = await this.IsAuthorizedAsync(item.Page, cancellationToken);
                decisions.Add(component, allowed);
            }

            if (allowed) visible.Add(item);
        }

        return visible;
    }

    public Task<bool> IsRegisteredRouteAuthorizedAsync(string routeTemplate, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return pageCatalog.TryGetRegisteredPage(routeTemplate, out var page)
            ? this.IsAuthorizedAsync(page, cancellationToken)
            : Task.FromResult(false);
    }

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
        catch (Exception error)
        {
            // A handler can include request data in its exception. Only log static component metadata and the error type.
            logger.LogWarning("Page policy evaluation failed for {Page} ({ErrorType}). Access denied.",
                page.FullName, error.GetType().FullName);
            return PageAccessStatus.Forbidden;
        }
    }

    private async Task<PageAccessResult> EvaluatePermissionAsync(Type page, string permission, CancellationToken ct)
    {
        try
        {
            var decision = await authorizer.AuthorizeAsync(permission, ct: ct);
            ct.ThrowIfCancellationRequested();
            if (decision.IsAllowed) return new(PageAccessStatus.Allowed);
            return new(decision.FailureKind == PermissionFailureKind.Unauthenticated
                ? PageAccessStatus.Unauthenticated : PageAccessStatus.Forbidden, decision.ReasonCode == "Unconfigured", permission);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            logger.LogWarning("Permission {Permission} evaluation failed for {Page} ({ErrorType}). Access denied.",
                permission, page.FullName, error.GetType().FullName);
            return new(PageAccessStatus.Forbidden);
        }
    }
}
