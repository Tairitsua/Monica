using System.Security.Claims;
using Monica.Core.Identity;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Models;

namespace Monica.Authority.Identity.Services;

/// <summary>Reads the current operation or a caller-supplied principal without a system identity fallback.</summary>
public class CurrentUser : CurrentUserBase, ICurrentUser
{
    private readonly ICallerPrincipalResolver? _resolver;
    private readonly ClaimsPrincipal? _principal;

    public CurrentUser(ICallerPrincipalResolver resolver) => _resolver = resolver;

    public CurrentUser(ClaimsPrincipal principal) => _principal = principal;

    public override ClaimsPrincipal ClaimsPrincipal => _principal ?? _resolver!.Principal;

    public virtual string? RoleId => FindClaimValue(AuthorityClaimTypes.RoleId);

    public virtual string? Nickname => FindClaimValue(AuthorityClaimTypes.Nickname);


    public virtual string? Username => FindClaimValue(AuthorityClaimTypes.Username);

    public virtual string? Id => FindClaimValue(AuthorityClaimTypes.UserId);
}
