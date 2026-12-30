using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;

namespace Roles.Ordering.Reporting;

/// <summary>Maps explicit grants from authenticated identities to application permissions in Ordering.</summary>
public sealed class OrderingGrantHandler : AuthorizationHandler<PermissionGrantRequirement>
{
    public const string ReadBacklog = "Ordering.ReadBacklog";

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
    {
        var permission = requirement.Permission;
        if (permission is { Scope: PermissionScope.Application, Group: "Ordering" } &&
            context.User.Identities.Any(identity => identity.IsAuthenticated && identity.HasClaim("permission", permission.Name)))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }

    /// <summary>The reporting worker receives just one business grant.</summary>
    public static Claim[] WorkerClaims() => [new(ClaimTypes.Name, "backlog-worker"), new("permission", ReadBacklog)];
}
