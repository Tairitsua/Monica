using System.Security.Claims;
using Monica.Core.Authorization.Models;

namespace Monica.Core.Authorization;

/// <summary>Scoped, uncached authorization for the current caller or an explicitly supplied trusted principal.</summary>
public interface IPermissionAuthorizer
{
    /// <summary>Checks an operation at its authoritative boundary, failing closed for missing required resources.</summary>
    Task<PermissionDecision> AuthorizeAsync(string permission, object? resource = null, CancellationToken ct = default);

    /// <summary>Checks the supplied principal instead of resolving the ambient caller.</summary>
    Task<PermissionDecision> AuthorizeAsync(ClaimsPrincipal principal, string permission, object? resource = null,
        CancellationToken ct = default);

    /// <summary>Returns presentation state only. Always authorize again when performing the operation.</summary>
    Task<PermissionAvailability> EvaluateAvailabilityAsync(string permission, object? resource = null,
        CancellationToken ct = default);

    /// <summary>Checks distinct names sequentially against one principal snapshot without resources.</summary>
    Task<IReadOnlyDictionary<string, PermissionDecision>> AuthorizeBatchAsync(IEnumerable<string> permissions,
        CancellationToken ct = default);
}
