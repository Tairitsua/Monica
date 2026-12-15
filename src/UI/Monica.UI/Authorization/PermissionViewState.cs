using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;

namespace Monica.UI.Authorization;

/// <summary>Presentation state for one interaction. A missing resource has no authorization decision.</summary>
public sealed record MoAuthorizeContext(PermissionAvailability Availability, PermissionDecision? Decision)
{
    public bool IsAllowed => Availability == PermissionAvailability.Allowed;
}

/// <summary>Evaluates fresh presentation state without retaining decisions in a circuit.</summary>
public sealed class PermissionViewState(IPermissionAuthorizer authorizer, IPermissionCatalog catalog)
{
    /// <summary>Evaluates a single view, deferring a required resource until it is available.</summary>
    public async Task<MoAuthorizeContext> EvaluateAsync(string permission, object? resource = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (resource is null && catalog.GetPolicy(permission).EffectiveResourceMode == PermissionResourceMode.Required)
            return new(PermissionAvailability.RequiresResource, null);
        var decision = await authorizer.AuthorizeAsync(permission, resource, ct);
        return new(decision.IsAllowed ? PermissionAvailability.Allowed : PermissionAvailability.Denied, decision);
    }

    /// <summary>Evaluates a set of controls with one caller snapshot. Refresh after every identity or resource change.</summary>
    public async Task<IReadOnlyDictionary<string, MoAuthorizeContext>> EvaluateBatchAsync(
        IEnumerable<string> permissions, CancellationToken ct = default)
    {
        var decisions = await authorizer.AuthorizeBatchAsync(permissions, ct);
        return decisions.ToDictionary(pair => pair.Key, pair =>
            catalog.GetPolicy(pair.Key).EffectiveResourceMode == PermissionResourceMode.Required
                ? new MoAuthorizeContext(PermissionAvailability.RequiresResource, null)
                : new MoAuthorizeContext(pair.Value.IsAllowed ? PermissionAvailability.Allowed : PermissionAvailability.Denied,
                    pair.Value), StringComparer.OrdinalIgnoreCase);
    }
}
