using System.Security.Claims;
using Monica.Authority.Identity.Models;

namespace Monica.Core.Identity;

/// <summary>Stable audit identity and display name captured from the same authenticated identity.</summary>
public sealed record CallerIdentity(string? Id, string? Name)
{
    /// <summary>
    /// Reads Monica, standard or subject identity claims. Anonymous calls have no user ID and
    /// never inherit an account from request data. This projection does not grant access.
    /// </summary>
    public static CallerIdentity FromPrincipal(ClaimsPrincipal principal)
    {
        var identity = principal.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated);
        if (identity is null) return new(null, "Anonymous");

        var id = identity.FindFirst(AuthorityClaimTypes.UserId) ?? identity.FindFirst(ClaimTypes.NameIdentifier) ?? identity.FindFirst("sub");
        return new(id?.Value, identity.FindFirst(AuthorityClaimTypes.Nickname)?.Value ?? identity.Name ?? id?.Value);
    }
}
