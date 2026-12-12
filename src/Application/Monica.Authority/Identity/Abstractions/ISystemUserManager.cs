using System.Security.Claims;
using Monica.Authority.Identity.Models;

namespace Monica.Authority.Identity.Abstractions;

/// <summary>Resolves system identities configured at host startup. Treat their definitions as read-only.</summary>
public interface ISystemUserManager
{
    /// <summary>Checks the system user ID prefix.</summary>
    bool IsSystemUser(IAuthorityUser userInfo);
    /// <summary>Gets the current account's access token, reused for the first half of its lifetime.</summary>
    string GetTokenOfCurSystemUser();
    /// <summary>Returns new claims for the current account.</summary>
    List<Claim> GetCurSystemUserClaims();
    /// <summary>Creates a principal for the current account.</summary>
    ClaimsPrincipal GetCurSystemUserPrinciple();
    /// <summary>Gets the configuration for the selected account.</summary>
    SystemUserOptions.SystemUserInfo GetSystemUserInfo<T>(T userEnum) where T : struct, Enum;
    /// <summary>Gets the selected account's access token, reused for the first half of its lifetime.</summary>
    string GetTokenOfSystemUser<T>(T userEnum) where T : struct, Enum;
    /// <summary>Returns new claims for the selected account.</summary>
    List<Claim> GetSystemUserClaims<T>(T userEnum) where T : struct, Enum;
    /// <summary>Creates a principal for the selected account.</summary>
    ClaimsPrincipal GetSystemUserPrinciple<T>(T userEnum) where T : struct, Enum;
    /// <summary>Enumerates the accounts configured for this host.</summary>
    IEnumerable<SystemUserOptions.SystemUserInfo> GetAllSystemUserInfos();
}
