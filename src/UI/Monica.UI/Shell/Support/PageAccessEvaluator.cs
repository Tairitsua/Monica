using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Separates unavailable routes from login and permission failures.</summary>
public enum PageAccessStatus { Allowed, NotFound, Unauthenticated, Forbidden }

/// <summary>Setup diagnostics may be displayed only in Development.</summary>
public readonly record struct PageAccessResult(PageAccessStatus Status, bool IsUnconfigured = false, string? Permission = null);

/// <summary>Evaluates navigation and direct page access against the live scoped principal.</summary>
public sealed class PageAccessEvaluator(IPageCatalog pageCatalog, IPermissionAuthorizer authorizer)
{
    /// <summary>Checks every distinct permission on aliases of an enabled component to prevent route bypass.</summary>
    public async Task<PageAccessResult> EvaluateRouteAsync(Type pageComponentType, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!pageCatalog.IsComponentEnabled(pageComponentType)) return new(PageAccessStatus.NotFound);
        var permissions = pageCatalog.GetRegisteredPages().Where(p => p.ComponentType == pageComponentType)
            .Select(p => p.RequiredPermission).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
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

    /// <summary>Checks a registered route, including hidden destinations.</summary>
    public Task<bool> IsAuthorizedAsync(string route, CancellationToken cancellationToken = default)
    {
        var normalized = route.Trim().Trim('/');
        var page = pageCatalog.GetRegisteredPages().FirstOrDefault(p =>
            string.Equals(p.Route, normalized, StringComparison.OrdinalIgnoreCase));
        return page is null ? Task.FromResult(false) : IsAuthorizedAsync(page, cancellationToken);
    }

    /// <summary>Checks a registered page before starting protected work.</summary>
    public async Task<bool> IsAuthorizedAsync(PageDefinition page, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return page.RequiredPermission is null ||
               (await EvaluateAsync(page.RequiredPermission, cancellationToken)).Status == PageAccessStatus.Allowed;
    }

    /// <summary>Checks whether a navigation item may be displayed.</summary>
    public Task<bool> IsAuthorizedAsync(NavigationItem navigationItem, CancellationToken cancellationToken = default)
        => IsAuthorizedAsync(navigationItem.Page, cancellationToken);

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
