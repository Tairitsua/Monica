namespace Monica.Authority.Authentication.Models;

/// <summary>A signed bearer credential and its UTC validity window. Never log the token.</summary>
public sealed class IssuedAccessToken
{
    /// <summary>Encoded JWT without the Bearer prefix.</summary>
    public required string Token { get; init; }
    /// <summary>Time of issuance in UTC.</summary>
    public required DateTimeOffset IssuedAt { get; init; }
    /// <summary>Exclusive expiration in UTC.</summary>
    public required DateTimeOffset ExpiresAt { get; init; }
}
