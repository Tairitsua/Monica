using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Authentication.Models;
using Monica.Authority.Identity.Models;
using Monica.Core.Authorization.Exceptions;
using Monica.Modules;

namespace Monica.Authority.Authentication.Services;

internal sealed class JwtAuthManager(IOptions<ModuleAuthenticationOption> options, TimeProvider clock)
    : IJwtAuthManager, IAccessTokenIssuer
{
    private sealed record Session(string Subject, DateTimeOffset ExpiresAt);

    private readonly ModuleAuthenticationOption _options = options.Value;
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private DateTimeOffset _nextSweep;

    IssuedAccessToken IAccessTokenIssuer.Issue(Claim[] claims) => Sign(claims);

    private IssuedAccessToken Sign(Claim[] claims)
    {
        var issued = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds());
        var expires = issued.AddMinutes(_options.AccessTokenExpiration);
        var jwt = new JwtSecurityToken(_options.Issuer, _options.Audience, claims,
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(_options.SecurityKey, SecurityAlgorithms.HmacSha256));
        return new IssuedAccessToken
        {
            Token = new JwtSecurityTokenHandler().WriteToken(jwt),
            IssuedAt = issued,
            ExpiresAt = expires
        };
    }

    public JwtAuthResult Issue(Claim[] claims)
    {
        var subject = Subject(claims);
        return Commit(subject, claims, null);
    }

    public async Task<JwtAuthResult> RefreshAsync(string refreshToken, string accessToken,
        Func<string, CancellationToken, Task<Claim[]?>> loadClaims, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Session session;
        lock (_gate)
        {
            session = RequireSession(refreshToken);
        }

        ValidateSubject(accessToken, session.Subject);
        var claims = await loadClaims(session.Subject, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (claims is null)
        {
            lock (_gate) _sessions.Remove(refreshToken);
            throw Rejected();
        }
        if (Subject(claims) != session.Subject) throw Rejected();

        return Commit(session.Subject, claims, refreshToken);
    }

    private JwtAuthResult Commit(string subject, Claim[] claims, string? previous)
    {
        var access = Sign(claims);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            // A concurrent refresh, logout or expiry may have won while the application was loading claims.
            if (previous is not null)
            {
                RequireSession(previous);
                _sessions.Remove(previous);
            }

            var now = clock.GetUtcNow();
            if (now >= _nextSweep)
            {
                RemoveWhere(session => session.ExpiresAt <= now);
                _nextSweep = now.AddMinutes(1);
            }
            _sessions.Add(token, new Session(subject, now.AddMinutes(_options.RefreshTokenExpiration)));
        }
        return new JwtAuthResult
        {
            AccessToken = access.Token,
            RefreshToken = token,
            ExpiresAt = access.ExpiresAt.UtcDateTime
        };
    }

    private Session RequireSession(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || !_sessions.TryGetValue(token, out var session)) throw Rejected();
        if (session.ExpiresAt > clock.GetUtcNow()) return session;
        _sessions.Remove(token);
        throw Rejected();
    }

    private static string Subject(IEnumerable<Claim> claims)
    {
        string? subject = null;
        foreach (var claim in claims)
        {
            if (claim.Type != AuthorityClaimTypes.UserId) continue;
            if (subject is not null) throw Rejected();
            subject = claim.Value;
        }
        return !string.IsNullOrWhiteSpace(subject) ? subject : throw Rejected();
    }

    private void ValidateSubject(string accessToken, string subject)
    {
        var validation = _options.CreateValidationParameters();
        // Refresh accepts an expired credential, but still requires an expiry and a valid start time.
        validation.LifetimeValidator = (start, end, _, _) => end.HasValue &&
            (!start.HasValue || (start < end && start <= clock.GetUtcNow().UtcDateTime));
        try
        {
            var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
                .ValidateToken(accessToken, validation, out _);
            if (Subject(principal.Claims) != subject) throw Rejected();
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            throw Rejected();
        }
    }

    public void RevokeAll(string subject)
    {
        lock (_gate) RemoveWhere(session => session.Subject == subject);
    }

    private void RemoveWhere(Func<Session, bool> matches)
    {
        foreach (var (token, session) in _sessions)
            if (matches(session)) _sessions.Remove(token);
    }

    private static AuthorizationException Rejected() => new(AuthorizationException.ExceptionType.RefreshTokenExpired);
}
