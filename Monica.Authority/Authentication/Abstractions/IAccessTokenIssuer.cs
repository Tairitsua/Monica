using System.Security.Claims;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>
/// Signs JWT access tokens for callers that need bearer access only, such as service-to-service calls.
/// </summary>
/// <remarks>
/// No refresh token is issued or registered. Resolve <see cref="IJwtAuthManager" /> when the caller needs one.
/// </remarks>
public interface IAccessTokenIssuer
{
    /// <summary>
    /// Signs an access token that carries the given claims.
    /// </summary>
    /// <param name="username">The name of the user the token is issued for. It is not written into the token.</param>
    /// <param name="claims">The claims embedded in the token.</param>
    /// <param name="now">
    /// The issuance time, or <see langword="null" /> for the current local time. Any <see cref="DateTimeKind" /> is
    /// accepted; the signed <c>exp</c> claim is always a UTC instant.
    /// </param>
    /// <returns>The signed access token.</returns>
    string GenerateTokens(string username, Claim[] claims, DateTime? now = null);
}