using System.Security.Claims;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>Issues an access token without creating a refresh session.</summary>
public interface IAccessTokenIssuer
{
    /// <summary>
    /// Signs the supplied claims. The built-in issuer takes identity from the claims and defaults to UTC now.
    /// Custom issuers for system accounts must honor the configured access-token lifetime.
    /// </summary>
    string GenerateTokens(string username, Claim[] claims, DateTime? now = null);
}
