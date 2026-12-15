using System.Security.Claims;
using Monica.Authority.Identity.Abstractions;
using Monica.Tool.Extensions;

namespace Monica.Authority.Identity.Services;

public abstract class CurrentUserBase : ICurrentUserBase
{
    public abstract ClaimsPrincipal ClaimsPrincipal { get; }

    public virtual bool IsAuthenticated => ClaimsPrincipal.Identity?.IsAuthenticated is true;
    public virtual Claim? FindClaim(string claimType)
    {
        return ClaimsPrincipal.Claims.FirstOrDefault(c => c.Type == claimType);
    }

    public virtual Claim[] FindClaims(string claimType)
    {
        return ClaimsPrincipal.Claims.Where(c => c.Type == claimType).ToArray();
    }

    public virtual Claim[] GetAllClaims()
    {
        return ClaimsPrincipal.Claims.ToArray();
    }

    public string? FindClaimValue(string claimType)
    {
        return FindClaim(claimType)?.Value;
    }

    public T FindClaimValue<T>(string claimType) where T : struct
    {
        var claimValue = FindClaimValue(claimType);
        if (claimValue == null) return default;

        return claimValue.To<T>();
    }
}
