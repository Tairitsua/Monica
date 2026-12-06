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

public class JwtAuthManager(
    IOptions<ModuleAuthenticationOption> jwtTokenConfig,
    AuthorityMessageLocalizer authorityLocalizer) : IJwtAuthManager, IAccessTokenIssuer
{
    protected ModuleAuthenticationOption JwtTokenConfig => jwtTokenConfig.Value;
    public IImmutableDictionary<string, RefreshToken> UsersRefreshTokensReadOnlyDictionary => _usersRefreshTokens.ToImmutableDictionary();
    private readonly ConcurrentDictionary<string, RefreshToken> _usersRefreshTokens = new();  // can store in a database or a distributed cache

    // ExpireAt is stored in UTC, so the caller's clock is converted before it is compared.
    public void RemoveExpiredRefreshTokens(DateTime now)
    {
        var currentTime = now.ToUniversalTime();
        var expiredTokens = _usersRefreshTokens.Where(x => x.Value.ExpireAt < currentTime).ToList();
        foreach (var expiredToken in expiredTokens)
        {
            _usersRefreshTokens.TryRemove(expiredToken.Key, out _);
        }
    }

    // can be more specific to ip, user agent, device name, etc.
    public void RemoveRefreshTokenByUsername(string username)
    {
        var refreshTokens = _usersRefreshTokens.Where(x => x.Value.Username == username).ToList();
        foreach (var refreshToken in refreshTokens)
        {
            _usersRefreshTokens.TryRemove(refreshToken.Key, out _);
        }
    }

    public JwtAuthResult GenerateTokens(string username, Claim[] claims, DateTime? now = null)
    {
        now ??= DateTime.Now;
        var (accessToken, accessExpiresAt) = CreateAccessToken(claims, now.Value);

        // Sweeping before the registration keeps the returned refresh token listed and bounds the store to the
        // sign-ins and refreshes of one refresh-token lifetime.
        RemoveExpiredRefreshTokens(now.Value);
        var refreshToken = new RefreshToken
        {
            Username = username,
            TokenString = GenerateRefreshTokenString(),
            ExpireAt = now.Value.ToUniversalTime().AddMinutes(JwtTokenConfig.RefreshTokenExpiration)
        };
        _usersRefreshTokens.AddOrUpdate(refreshToken.TokenString, refreshToken, (_, _) => refreshToken);

        return new JwtAuthResult
        {
            AccessToken = accessToken,
            ExpiresAt = accessExpiresAt,
            RefreshTokenObj = refreshToken
        };
    }

    public JwtAuthResult Refresh(string refreshToken, string accessToken, DateTime? now = null)
    {
        now ??= DateTime.Now;
        var (principal, jwtToken) = DecodeJwtToken(accessToken);
        if (jwtToken == null || !jwtToken.Header.Alg.Equals(SecurityAlgorithms.HmacSha256Signature))
        {
            throw new SecurityTokenException(authorityLocalizer.GetInvalidTokenMessage());
        }

        var username = principal.AsCurrentUser().Username;
        if (!_usersRefreshTokens.TryGetValue(refreshToken, out var existingRefreshToken))
        {
            throw new AuthorizationException(AuthorizationException.ExceptionType.RefreshTokenExpired);
        }
        if (existingRefreshToken.Username != username || existingRefreshToken.ExpireAt < now.Value.ToUniversalTime())
        {
            throw new AuthorizationException(AuthorizationException.ExceptionType.RefreshTokenExpired);
        }

        return GenerateTokens(username, principal.Claims.ToArray(), now); // need to recover the original claims
    }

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

    private static string GenerateRefreshTokenString()
    {
        var randomNumber = new byte[32];
        using var randomNumberGenerator = RandomNumberGenerator.Create();
        randomNumberGenerator.GetBytes(randomNumber);
        return Convert.ToBase64String(randomNumber);
    }

    string IAccessTokenIssuer.GenerateTokens(string username, Claim[] claims, DateTime? now)
    {
        return CreateAccessToken(claims, now ?? DateTime.Now).AccessToken;
    }

    private (string AccessToken, DateTime ExpiresAt) CreateAccessToken(Claim[] claims, DateTime now)
    {
        var expires = now.AddMinutes(JwtTokenConfig.AccessTokenExpiration);
        var shouldAddAudienceClaim = string.IsNullOrWhiteSpace(claims.FirstOrDefault(x => x.Type == JwtRegisteredClaimNames.Aud)?.Value);
        var jwtToken = new JwtSecurityToken(
            JwtTokenConfig.Issuer,
            shouldAddAudienceClaim ? JwtTokenConfig.Audience : string.Empty,
            claims,
            expires: expires,
            signingCredentials: new SigningCredentials(JwtTokenConfig.SecurityKey, SecurityAlgorithms.HmacSha256Signature));
        return (new JwtSecurityTokenHandler().WriteToken(jwtToken), expires);
    }
}
