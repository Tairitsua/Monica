# Authenticate with JWT bearer tokens

## Configure the issuing host

Add an explicit `Monica.Authority` reference for Monica JWT support. `Monica.Application` and `Monica.WebApi` can use other ASP.NET Core schemes. Call `monica.AddAuthentication(options => { ... })` in a web host. Set `Issuer`, `Audience` and a stable, protected `Secret` shared only by trusted signers and validators. Use high-entropy ASCII key material without trailing NULs. Only Development permits the public placeholder. The default access lifetime is 60 minutes and the refresh lifetime is 120 minutes. Both settings use minutes.

Bearer validation checks the signature, issuer, audience and lifetime with one minute of clock skew. Keep tokens out of logs and URLs. For transports that require query-string credentials, opt in with `AllowQueryStringAccessTokens("/hubs/orders")` on the registration and restrict request logging. See [middleware and CORS](access-control.md#configure-jwt-and-cors-independently).

## Sign in, refresh and sign out

After verifying credentials and account state, the application supplies claims with exactly one nonblank `AuthorityClaimTypes.UserId` (`uid`). Use a stable subject independent of the login name. Include only the current [business grants](application-authorization.md). The application owns password hashing, account recovery, tenant checks and role storage.

1. Call `IJwtAuthManager.Issue(claims)`. Return the pair only to its owner over TLS. `JwtAuthResult.ExpiresAt` is the UTC access expiration.
2. Call `await sessions.RefreshAsync(refreshToken, accessToken, LoadClaimsAsync, ct)` with the raw tokens. An expired access token can prove the same signed subject. The issuer validates the pair before invoking `Task<Claim[]?> LoadClaimsAsync(string subject, CancellationToken ct)`. Reload active membership, permitted scope and current grants from trusted storage. Return claims with the same subject. Return `null` to reject the account and close the refresh session. Throw on a transient lookup failure so the caller can retry. The issuer never copies the old grants.
3. Save both returned tokens together. Each successful rotation consumes the previous refresh token and starts a fresh refresh lifetime. Serialize refreshes for a session. Two overlapping requests can both load claims, but only one can rotate the same credential.
4. Call `sessions.RevokeAll(subject)` on logout to revoke every refresh session for that subject on this host. Signed bearer tokens can remain usable until expiration plus validation skew. Use a current-state grant check for faster revocation.

The refresh store lives in one running host. A restart loses sessions and another instance cannot redeem them. Issuing pairs sweeps expired entries at most once per active minute. A session carries only its subject and expiry. Use a dedicated identity provider when consent scopes, client bindings, tenant boundaries or distributed session persistence must be tracked per session.

## Supply a service identity

For a trusted worker, define a fixed application identity and minimal grants. Use `CallerPrincipalScope.Use(principal)` around the local operation. For remote calls, implement `IOutboundCredentialProvider` and call `IAccessTokenIssuer.Issue(claims)` only at the trusted boundary. It returns `Token`, `IssuedAt` and `ExpiresAt` in UTC without creating a refresh session. Reuse a token only for that identity and renew before expiry.

Preserve explicit anonymous and interactive callers. Never elevate a missing caller or mint a service token based on a username, a GUID pattern or claims from a request. See `RoleSplit/OrderingHost.cs` in the reference application for an explicit worker scope and a separate peer admission check.
