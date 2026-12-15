using Microsoft.AspNetCore.Builder;

namespace Monica.Core.Authorization;

/// <summary>Declares the permission and which boundary owns its enforcement.</summary>
public sealed record PermissionEndpointMetadata(string Permission, bool InFacade);

/// <summary>Opts a migrated operational endpoint or endpoint group into startup access-contract validation.</summary>
public sealed class OperationalAccessContract;

/// <summary>Declares explicit operational access at the enforcing boundary.</summary>
public static class PermissionEndpointExtensions
{
    /// <summary>Requires a resource-free permission in ASP.NET Core authorization middleware.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
        => builder.RequireAuthorization(PermissionPolicyNames.For(permission))
            .WithMetadata(new PermissionEndpointMetadata(permission, false));

    /// <summary>Records a contract only. The facade or handler must authorize on every call after loading its resource.</summary>
    public static TBuilder AuthorizeInFacade<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new PermissionEndpointMetadata(permission, true));
}
