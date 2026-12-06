using System.Text.Json.Serialization;

namespace Monica.Authority.Authentication.Models;

public class JwtAuthResult
{
    public string AccessToken { get; set; } = string.Empty;
    public string RefreshToken => RefreshTokenObj.TokenString;

    /// <summary>
    /// Token type
    /// </summary>
    public string TokenType => "bearer";
    /// <summary>
    /// Expiration time of the access token, derived from the issuance time in the <see cref="DateTimeKind" /> the
    /// caller passed, or from the current local time when none was passed.
    /// </summary>
    /// <remarks>The signed token always carries this instant as a UTC <c>exp</c> claim.</remarks>
    public DateTime ExpiresAt { get; set; }
    [JsonIgnore]
    public RefreshToken RefreshTokenObj { get; set; } = new();
}
