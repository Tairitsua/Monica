using System.Collections.Immutable;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Monica.Authority.Authentication.Models;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>
/// Issues JWT access tokens together with the refresh tokens that replace them.
/// </summary>
/// <remarks>
/// Refresh tokens are held in process memory: replicas do not share them, and a restart discards them. Expired
/// entries are removed whenever a refresh token is registered, which keeps the store bounded by the sign-ins and
/// refreshes of one refresh-token lifetime.
/// </remarks>
public interface IJwtAuthManager
{
    /// <summary>
    /// Gets a snapshot of the registered refresh tokens, keyed by token string.
    /// </summary>
    IImmutableDictionary<string, RefreshToken> UsersRefreshTokensReadOnlyDictionary { get; }

    /// <summary>
    /// Signs an access token and registers a refresh token for the user.
    /// </summary>
    /// <param name="username">
    /// The name of the user the tokens are issued for. It is recorded with the refresh token and not written into
    /// the access token.
    /// </param>
    /// <param name="claims">The claims embedded in the access token.</param>
    /// <param name="now">
    /// The issuance time, or <see langword="null" /> for the current local time. Any <see cref="DateTimeKind" /> is
    /// accepted: an unspecified value is treated as local time.
    /// </param>
    JwtAuthResult GenerateTokens(string username, Claim[] claims, DateTime? now = null);

    /// <summary>
    /// Signs a new token pair for the user named by an access token signed by this manager, carrying its claims.
    /// </summary>
    /// <param name="refreshToken">The refresh token issued with the access token being replaced.</param>
    /// <param name="accessToken">The access token whose claims are issued again. Its lifetime is not checked.</param>
    /// <param name="now">
    /// The current time, or <see langword="null" /> for the current local time. Any <see cref="DateTimeKind" /> is
    /// accepted: an unspecified value is treated as local time.
    /// </param>
    /// <exception cref="Authorization.Exceptions.AuthorizationException">
    /// The refresh token is unknown, was issued for another user, or has expired.
    /// </exception>
    /// <exception cref="Microsoft.IdentityModel.Tokens.SecurityTokenException">
    /// The access token is missing or was not signed by this manager.
    /// </exception>
    JwtAuthResult Refresh(string refreshToken, string accessToken, DateTime? now = null);

    /// <summary>
    /// Removes the refresh tokens that expired before the given time.
    /// </summary>
    /// <param name="now">
    /// Any <see cref="DateTimeKind" /> is accepted: an unspecified value is treated as local time.
    /// </param>
    void RemoveExpiredRefreshTokens(DateTime now);

    /// <summary>
    /// Removes every refresh token issued for the user.
    /// </summary>
    void RemoveRefreshTokenByUsername(string username);

    /// <summary>
    /// Validates a JWT bearer token and returns its principal together with the decoded token.
    /// </summary>
    (ClaimsPrincipal, JwtSecurityToken?) DecodeJwtToken(string token);
}
