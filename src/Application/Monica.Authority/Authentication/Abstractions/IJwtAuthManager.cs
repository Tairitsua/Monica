using System.Security.Claims;
using Monica.Authority.Authentication.Models;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>Owns independent login sessions in one host. A restart discards all refresh credentials.</summary>
public interface IJwtAuthManager
{
    /// <summary>Opens a session for exactly one stable, nonempty uid. The application authenticates the account first.</summary>
    JwtAuthResult Issue(Claim[] claims);

    /// <summary>
    /// Validates the host-local session and signed access token for the same uid. Access token expiry is allowed.
    /// Calls the application outside the session lock to recheck the account and rebuild its current identity claims.
    /// Return null to reject and invalidate the refresh credential. Cancellation or an exception leaves it unspent.
    /// Only one concurrent refresh can rotate the credential. Revocation during a lookup prevents issuance.
    /// </summary>
    /// <remarks>Use trusted claims for the same uid and audience. Do not pass JWT envelope fields or client-provided permissions.</remarks>
    Task<JwtAuthResult> RefreshAsync(string refreshToken, string accessToken,
        Func<string, CancellationToken, Task<Claim[]?>> loadClaims, CancellationToken cancellationToken = default);

    /// <summary>Revokes all refresh sessions for this uid on this host. Existing access tokens keep their expiry.</summary>
    void RevokeAll(string subject);
}
