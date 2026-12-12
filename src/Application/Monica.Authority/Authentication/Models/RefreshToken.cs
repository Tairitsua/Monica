namespace Monica.Authority.Authentication.Models;

/// <summary>A host-local refresh session. Its expiration is an exclusive UTC instant.</summary>
public class RefreshToken
{
    public string Username { get; init; } = string.Empty;
    public string TokenString { get; init; } = string.Empty;
    public DateTime ExpireAt { get; init; }
}
