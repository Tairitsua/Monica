using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Models;
using Monica.Authority.Localization;
using Monica.Modules;
using User = Monica.Authority.Identity.Models.SystemUserOptions.SystemUserInfo;

namespace Monica.Authority.Identity.Services;

internal class SystemUserManager(
    IAccessTokenIssuer manager,
    IOptions<SystemUserOptions> options,
    IOptions<ModuleAuthenticationOption> authentication,
    TimeProvider clock,
    AuthorityMessageLocalizer localizer) : ISystemUserManager
{
    private readonly SystemUserOptions _options = options.Value;
    private readonly TimeSpan _reusePeriod = TimeSpan.FromMinutes(authentication.Value.AccessTokenExpiration) / 2;
    private readonly ConcurrentDictionary<User, (string Token, DateTime RenewAt)> _tokens = new();

    private User Current => Find(_options.CurrentSystemUserEnum ??
        throw new InvalidOperationException(localizer.GetCurrentSystemUserNotConfiguredMessage()));

    private User Find(object key) => _options.InfoDict.TryGetValue(key, out var user)
        ? user
        : throw new InvalidOperationException(localizer.GetSystemUserEnumNotConfiguredMessage(key));

    public User GetSystemUserInfo<T>(T userEnum) where T : struct, Enum => Find(userEnum);

    public IEnumerable<User> GetAllSystemUserInfos() => _options.InfoDict.Values;

    public bool IsSystemUser(IAuthorityUser userInfo) =>
        userInfo.Id?.StartsWith("00000000-0000-0000-0000-", StringComparison.Ordinal) == true;

    public string GetTokenOfCurSystemUser() => GetToken(Current);

    public string GetTokenOfSystemUser<T>(T userEnum) where T : struct, Enum => GetToken(Find(userEnum));

    private string GetToken(User user)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (_tokens.TryGetValue(user, out var cached) && now < cached.RenewAt) return cached.Token;

        var token = manager.GenerateTokens(user.Username, Claims(user), now);
        _tokens[user] = (token, now + _reusePeriod);
        return token;
    }

    public List<Claim> GetCurSystemUserClaims() => [.. Claims(Current)];

    public List<Claim> GetSystemUserClaims<T>(T userEnum) where T : struct, Enum => [.. Claims(Find(userEnum))];

    private static Claim[] Claims(User user) =>
    [
        new(AuthorityClaimTypes.Username, user.Username),
        new(AuthorityClaimTypes.UserId, user.UserId),
        new(AuthorityClaimTypes.Nickname, user.NickName)
    ];

    public ClaimsPrincipal GetCurSystemUserPrinciple() => new(new ClaimsIdentity(Claims(Current), "auto"));

    public ClaimsPrincipal GetSystemUserPrinciple<T>(T userEnum) where T : struct, Enum =>
        new(new ClaimsIdentity(Claims(Find(userEnum)), "auto"));
}
