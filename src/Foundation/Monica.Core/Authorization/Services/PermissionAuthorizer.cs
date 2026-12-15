using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;

namespace Monica.Core.Authorization;

internal sealed class PermissionAuthorizer(ICallerPrincipalResolver caller, IAuthorizationService authorization,
    IPermissionCatalog catalog) : IPermissionAuthorizer
{
    public async Task<PermissionDecision> AuthorizeAsync(string permission, object? resource = null, CancellationToken ct = default)
        => await AuthorizeAsync(await caller.GetPrincipalAsync(ct), permission, resource, ct);

    public async Task<PermissionDecision> AuthorizeAsync(ClaimsPrincipal principal, string permission,
        object? resource = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var policy = catalog.GetPolicy(permission);
        if (policy.RuleKind == PermissionRuleKind.Deny)
            return new(false, PermissionFailureKind.Forbidden, policy.ReasonCode);
        if (policy.EffectiveResourceMode == PermissionResourceMode.Required &&
            !policy.ResourceType!.IsInstanceOfType(resource))
            return new(false, PermissionFailureKind.Forbidden, "ResourceRequired");

        var result = await authorization.AuthorizeAsync(principal, resource, policy.PolicyName);
        ct.ThrowIfCancellationRequested();
        if (result.Succeeded) return new(true, PermissionFailureKind.None, null);
        var failure = principal.Identities.Any(i => i.IsAuthenticated)
            ? PermissionFailureKind.Forbidden : PermissionFailureKind.Unauthenticated;
        return new(false, failure, policy.ReasonCode ?? failure.ToString());
    }

    public async Task<PermissionAvailability> EvaluateAvailabilityAsync(string permission, object? resource = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (resource is null && catalog.GetPolicy(permission).EffectiveResourceMode == PermissionResourceMode.Required)
            return PermissionAvailability.RequiresResource;
        return (await AuthorizeAsync(permission, resource, ct)).IsAllowed
            ? PermissionAvailability.Allowed : PermissionAvailability.Denied;
    }

    public async Task<IReadOnlyDictionary<string, PermissionDecision>> AuthorizeBatchAsync(IEnumerable<string> permissions,
        CancellationToken ct = default)
    {
        var principal = await caller.GetPrincipalAsync(ct);
        var decisions = new Dictionary<string, PermissionDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var permission in permissions.Distinct(StringComparer.OrdinalIgnoreCase))
            decisions.Add(permission, await AuthorizeAsync(principal, permission, ct: ct));
        return decisions;
    }
}
