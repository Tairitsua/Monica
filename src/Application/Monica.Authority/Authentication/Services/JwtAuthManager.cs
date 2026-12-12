using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Authentication.Models;
using Monica.Authority.Authorization.Exceptions;
using Monica.Authority.Identity.Extensions;
using Monica.Authority.Localization;
using Monica.Modules;

namespace Monica.Authority.Authentication.Services;

/// <summary>Signs access tokens and owns this host's in-memory refresh sessions.</summary>
public class JwtAuthManager(
    IOptions<ModuleAuthenticationOption> jwtTokenConfig,
    AuthorityMessageLocalizer authorityLocalizer,
    TimeProvider clock) : IJwtAuthManager, IAccessTokenIssuer
{
    private readonly ConcurrentDictionary<string, RefreshToken> _refreshTokens = new();
    private long _lastSweepMinute;

    protected ModuleAuthenticationOption JwtTokenConfig => jwtTokenConfig.Value;

    private DateTime UtcNow(DateTime? now) => now?.ToUniversalTime() ?? clock.GetUtcNow().UtcDateTime;

    /// <inheritdoc />
    public IImmutableDictionary<string, RefreshToken> UsersRefreshTokensReadOnlyDictionary =>
        _refreshTokens.ToImmutableDictionary();

    /// <inheritdoc />
    public void RemoveExpiredRefreshTokens(DateTime now)
    {
        var utc = now.ToUniversalTime();
        foreach (var (key, token) in _refreshTokens)
        {
            if (token.ExpireAt <= utc) _refreshTokens.TryRemove(key, out _);
        }
    }

    /// <inheritdoc />
    public void RemoveRefreshTokenByUsername(string username)
    {
        foreach (var (key, token) in _refreshTokens)
        {
            if (token.Username == username) _refreshTokens.TryRemove(key, out _);
        }
    }

    string IAccessTokenIssuer.GenerateTokens(string username, Claim[] claims, DateTime? now) =>
        SignAccessToken(claims, UtcNow(now)).Token;

    private (string Token, DateTime ExpiresAt) SignAccessToken(Claim[] claims, DateTime issuedAt)
    {
        var expiresAt = issuedAt.AddMinutes(JwtTokenConfig.AccessTokenExpiration);
        var hasAudience = claims.Any(c => c.Type == JwtRegisteredClaimNames.Aud && !string.IsNullOrWhiteSpace(c.Value));
        var token = new JwtSecurityToken(
            JwtTokenConfig.Issuer,
            hasAudience ? null : JwtTokenConfig.Audience,
            claims,
            expires: expiresAt,
            signingCredentials: new SigningCredentials(JwtTokenConfig.SecurityKey, SecurityAlgorithms.HmacSha256Signature));
        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    /// <inheritdoc />
    public JwtAuthResult GenerateTokens(string username, Claim[] claims, DateTime? now = null)
    {
        var issuedAt = UtcNow(now);
        var (accessToken, expiresAt) = SignAccessToken(claims, issuedAt);
        var refresh = new RefreshToken
        {
            Username = username,
            TokenString = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ExpireAt = issuedAt.AddMinutes(JwtTokenConfig.RefreshTokenExpiration)
        };

        // Only pair issuance grows the store. Sweep on the first issuance in each UTC minute.
        var minute = issuedAt.Ticks / TimeSpan.TicksPerMinute;
        if (Interlocked.Exchange(ref _lastSweepMinute, minute) != minute) RemoveExpiredRefreshTokens(issuedAt);
        _refreshTokens[refresh.TokenString] = refresh;

        return new JwtAuthResult { AccessToken = accessToken, ExpiresAt = expiresAt, RefreshTokenObj = refresh };
    }

    /// <inheritdoc />
    public JwtAuthResult Refresh(string refreshToken, string accessToken, DateTime? now = null)
    {
        var utc = UtcNow(now);
        var (principal, jwtToken) = DecodeJwtToken(accessToken);
        if (jwtToken == null || !jwtToken.Header.Alg.Equals(SecurityAlgorithms.HmacSha256Signature))
        {
            throw new SecurityTokenException(authorityLocalizer.GetInvalidTokenMessage());
        }

        var username = principal.AsCurrentUser().Username;
        if (!_refreshTokens.TryGetValue(refreshToken, out var session) ||
            session.Username != username || session.ExpireAt <= utc)
        {
            throw new AuthorizationException(AuthorizationException.ExceptionType.RefreshTokenExpired);
        }

        return GenerateTokens(username, [.. principal.Claims], utc);
    }

    /// <inheritdoc />
    public (ClaimsPrincipal, JwtSecurityToken?) DecodeJwtToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new SecurityTokenException(authorityLocalizer.GetInvalidTokenMessage());
        }

        if (token.StartsWith("bearer", StringComparison.OrdinalIgnoreCase))
        {
            token = token[6..].TrimStart();
        }

        var principal = new JwtSecurityTokenHandler()
            .ValidateToken(token,
                new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtTokenConfig.Issuer,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = JwtTokenConfig.SecurityKey,
                    ValidAudience = JwtTokenConfig.Audience,
                    ValidateAudience = true,
                    ValidateLifetime = false, // Skip token lifetime validation
                    ClockSkew = TimeSpan.FromMinutes(1),
                },
                out var validatedToken);
        return (principal, validatedToken as JwtSecurityToken);
    }
}
