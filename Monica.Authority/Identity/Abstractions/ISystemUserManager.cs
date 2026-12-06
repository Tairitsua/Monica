using System.Security.Claims;
using Monica.Authority.Identity.Models;

namespace Monica.Authority.Identity.Abstractions;

/// <summary>
/// Interface for managing the current system user
/// </summary>
public interface ISystemUserManager
{
    /// <summary>
    /// Determines whether the current user information represents a system user
    /// </summary>
    /// <param name="userInfo"></param>
    /// <returns></returns>
    public bool IsSystemUser(IAuthorityUser userInfo);
    /// <summary>
    /// Gets a bearer access token for the current system user.
    /// </summary>
    /// <remarks>
    /// The token is reused while more than half of its access-token lifetime remains and is signed again after that,
    /// so repeated calls do not sign a token each time. No refresh token is registered.
    /// </remarks>
    /// <returns>The signed access token.</returns>
    public string GetTokenOfCurSystemUser();
    /// <summary>
    /// Gets the claims of the current system user
    /// </summary>
    /// <returns></returns>
    public List<Claim> GetCurSystemUserClaims();
    /// <summary>
    /// Gets the principal of the current system user
    /// </summary>
    /// <returns></returns>
    public ClaimsPrincipal GetCurSystemUserPrinciple();
    SystemUserOptions.SystemUserInfo GetSystemUserInfo<T>(T userEnum) where T : struct, Enum;
    /// <summary>
    /// Gets a bearer access token for the given system user, reused as described in
    /// <see cref="GetTokenOfCurSystemUser" />.
    /// </summary>
    string GetTokenOfSystemUser<T>(T userEnum) where T : struct, Enum;
    List<Claim> GetSystemUserClaims<T>(T userEnum) where T : struct, Enum;
    ClaimsPrincipal GetSystemUserPrinciple<T>(T userEnum) where T : struct, Enum;
    IEnumerable<SystemUserOptions.SystemUserInfo> GetAllSystemUserInfos();
}
