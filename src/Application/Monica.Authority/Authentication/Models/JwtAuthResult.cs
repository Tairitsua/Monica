namespace Monica.Authority.Authentication.Models;

/// <summary>A login or refresh result. Deliver only to the session owner and never log the credentials.</summary>
public sealed class JwtAuthResult
{
    /// <summary>Encoded access token without the Bearer prefix.</summary>
    public required string AccessToken { get; init; }
    /// <summary>Single-use credential for this host instance.</summary>
    public required string RefreshToken { get; init; }
    /// <summary>The bearer authentication scheme.</summary>
    public string TokenType => "bearer";
    /// <summary>Exclusive access token expiration in UTC.</summary>
    public required DateTime ExpiresAt { get; init; }
}
