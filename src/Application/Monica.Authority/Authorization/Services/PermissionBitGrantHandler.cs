using Microsoft.AspNetCore.Authorization;
using Monica.Authority.Authorization.Abstractions;
using Monica.Core.Authorization;

namespace Monica.Authority.Authorization.Services;

/// <summary>Grants a matching enum member from the evaluated principal. Other handlers can independently grant it.</summary>
public sealed class PermissionBitGrantHandler<TEnum>(IPermissionBitChecker<TEnum> checker)
    : AuthorizationHandler<PermissionGrantRequirement> where TEnum : struct, Enum
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
    {
        // Enum.TryParse also accepts numbers, whitespace and comma-separated combinations.
        var name = requirement.Permission.Name;
        if (Enum.IsDefined(typeof(TEnum), name) && checker.IsGranted(context.User, name))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
