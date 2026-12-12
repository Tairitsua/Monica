using System.Collections.Immutable;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Monica.Authority.Authentication.Models;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>Manages token pairs for one host. Restarting the host discards its refresh sessions.</summary>
public interface IJwtAuthManager
{
    /// <summary>Returns registered sessions as a snapshot. Expired entries may remain until the next sweep.</summary>
    IImmutableDictionary<string, RefreshToken> UsersRefreshTokensReadOnlyDictionary { get; }
    /// <summary>Issues a token pair. The first issuance in each UTC minute also removes expired sessions.</summary>
    JwtAuthResult GenerateTokens(string username, Claim[] claims, DateTime? now = null);
    /// <summary>Issues another pair for a matching, unexpired session. The original remains valid until expiry or removal.</summary>
    JwtAuthResult Refresh(string refreshToken, string accessToken, DateTime? now = null);
    /// <summary>Removes sessions expiring at or before the supplied instant. Local times are converted to UTC.</summary>
    void RemoveExpiredRefreshTokens(DateTime now);
    /// <summary>Revokes all refresh sessions for the exact username.</summary>
    void RemoveRefreshTokenByUsername(string username);
    /// <summary>Validates the signature, issuer and audience without enforcing access-token expiry for refresh.</summary>
    (ClaimsPrincipal, JwtSecurityToken?) DecodeJwtToken(string token);
}
