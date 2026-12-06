using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Models;
using Monica.Authority.Localization;
using Monica.Modules;

namespace Monica.Authority.Identity.Services;

internal class SystemUserManager(
    IAccessTokenIssuer manager,
    IOptions<SystemUserOptions> options,
    IOptions<ModuleAuthenticationOption> authenticationOptions,
    TimeProvider timeProvider,
    AuthorityMessageLocalizer authorityLocalizer) : ISystemUserManager
{
    private readonly SystemUserOptions _options = options.Value;
    private readonly ModuleAuthenticationOption _authenticationOptions = authenticationOptions.Value;
    private readonly ConcurrentDictionary<SystemUserOptions.SystemUserInfo, CachedAccessToken> _accessTokens = new();

    public SystemUserOptions.SystemUserInfo GetCurSystemUserInfo()
    {
        if (_options.CurrentSystemUserEnum == null)
        {
            throw new InvalidOperationException(authorityLocalizer.GetCurrentSystemUserNotConfiguredMessage());
        }

        return GetSystemUserInfoBase(_options.CurrentSystemUserEnum);
    }
    private SystemUserOptions.SystemUserInfo GetSystemUserInfoBase(object userEnum)
    {
        if (_options.InfoDict.TryGetValue(userEnum, out var systemUserInfo))
        {
            return systemUserInfo;
        }

        throw new InvalidOperationException(authorityLocalizer.GetSystemUserEnumNotConfiguredMessage(userEnum));
    }



    public SystemUserOptions.SystemUserInfo GetSystemUserInfo<T>(T userEnum) where T : struct, Enum
    {
        return GetSystemUserInfoBase(userEnum);
    }

    public IEnumerable<SystemUserOptions.SystemUserInfo> GetAllSystemUserInfos()
    {
        return _options.InfoDict.Values;
    }

    public bool IsSystemUser(IAuthorityUser userInfo)
    {
        if (userInfo.Id is { } id && id.StartsWith("00000000-0000-0000-0000-"))
        {
            return true;
        }

        return false;
    }

    public string GetTokenOfCurSystemUser()
    {
        var list = GetCurSystemUserClaims();
        var user = GetCurSystemUserInfo();
        return GetAccessToken(user, list);
    }
    public string GetTokenOfSystemUser<T>(T userEnum) where T : struct, Enum
    {
        var list = GetSystemUserClaims(userEnum);
        var user = GetSystemUserInfo(userEnum);
        return GetAccessToken(user, list);
    }

    // A token is reused while more than half of its lifetime remains, which leaves room for a request to reach its
    // receiver. Concurrent misses may each issue a token; every caller gets a valid one and the last write wins, so
    // the issuer never runs under a lock.
    private string GetAccessToken(SystemUserOptions.SystemUserInfo user, List<Claim> claims)
    {
        var lifetime = TimeSpan.FromMinutes(_authenticationOptions.AccessTokenExpiration);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (_accessTokens.TryGetValue(user, out var cached) && cached.ExpiresAt - now > lifetime / 2)
        {
            return cached.Token;
        }

        var issued = new CachedAccessToken(manager.GenerateTokens(user.Username, [.. claims], now), now + lifetime);
        _accessTokens[user] = issued;
        return issued.Token;
    }

    private sealed record CachedAccessToken(string Token, DateTime ExpiresAt);

    public List<Claim> GetCurSystemUserClaims()
    {
        if (_options.CurrentSystemUserEnum == null)
        {
            throw new InvalidOperationException(authorityLocalizer.GetCurrentSystemUserNotConfiguredMessage());
        }

        return GetSystemUserClaimsBase(_options.CurrentSystemUserEnum);
    }
    private List<Claim> GetSystemUserClaimsBase(object userEnum)
    {
        var user = GetSystemUserInfoBase(userEnum);
        var list = new List<Claim>
        {
            new(AuthorityClaimTypes.Username, user.Username),
            new(AuthorityClaimTypes.UserId,user.UserId),
            new(AuthorityClaimTypes.Nickname, user.NickName),
        };
        return list;
    }
    public List<Claim> GetSystemUserClaims<T>(T userEnum) where T : struct, Enum
    {
        return GetSystemUserClaimsBase(userEnum);
    }

    public ClaimsPrincipal GetCurSystemUserPrinciple()
    {
        return new ClaimsPrincipal(new ClaimsIdentity(GetCurSystemUserClaims(), "auto"));
    }
    public ClaimsPrincipal GetSystemUserPrinciple<T>(T userEnum) where T : struct, Enum
    {
        return GetSystemUserPrincipleBase(userEnum);
    }
    private ClaimsPrincipal GetSystemUserPrincipleBase(object userEnum)
    {
        var user = GetSystemUserClaimsBase(userEnum);
        return new ClaimsPrincipal(new ClaimsIdentity(user, "auto"));
    }
}
