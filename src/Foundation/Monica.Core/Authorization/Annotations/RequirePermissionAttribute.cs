using Microsoft.AspNetCore.Authorization;

namespace Monica.Core.Authorization;

/// <summary>Applies a resource-free Monica policy to a controller, action or execution entry point.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequirePermissionAttribute(string permission) : Attribute, IAuthorizeData
{
    public string Permission { get; } = permission;
    public string? Policy { get; set; } = PermissionPolicyNames.For(permission);
    public string? Roles { get; set; }
    public string? AuthenticationSchemes { get; set; }
}
