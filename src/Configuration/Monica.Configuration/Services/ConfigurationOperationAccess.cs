using System.Security.Claims;
using Monica.Configuration.Models;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Identity;
using Monica.Modules;

namespace Monica.Configuration.Services;

/// <summary>Authorizes and attributes one operation using a single caller snapshot, including interactive scopes.</summary>
internal sealed class ConfigurationOperationAccess(ICallerPrincipalResolver caller, IPermissionAuthorizer authorizer)
{
    internal Task<ConfigurationAccess> ReadAsync(CancellationToken ct) => ResolveAsync(ConfigurationPermissions.View, false, ct);
    internal Task<ConfigurationAccess> WriteAsync(CancellationToken ct) => ResolveAsync(ConfigurationPermissions.Edit, false, ct);
    internal Task<ConfigurationAccess> ReadForUpdateAsync(CancellationToken ct) => ResolveAsync(ConfigurationPermissions.Edit, true, ct);

    private async Task<ConfigurationAccess> ResolveAsync(string permission, bool requireView, CancellationToken ct)
    {
        var current = await caller.GetPrincipalAsync(ct);
        var principal = new ClaimsPrincipal(current.Identities.Select(identity => identity.Clone()));
        var decision = await authorizer.AuthorizeAsync(principal, permission, ct: ct);
        if (decision.IsAllowed && requireView)
            decision = await authorizer.AuthorizeAsync(principal, ConfigurationPermissions.View, ct: ct);

        var sensitive = decision.IsAllowed &&
            (await authorizer.AuthorizeAsync(principal, ConfigurationPermissions.ViewSensitive, ct: ct)).IsAllowed;
        var actor = CallerIdentity.FromPrincipal(principal);
        return new(decision, sensitive, new() { ModifierId = actor.Id, ModifierName = actor.Name });
    }
}

internal sealed record ConfigurationAccess(PermissionDecision Decision, bool Sensitive, ConfigurationMutationContext Context);
