namespace Monica.Authority.Authentication.Models;

public class RefreshToken
{
    public string Username { get; set; } = string.Empty;    // can be used for usage tracking
    // can optionally include other metadata, such as user agent, ip address, device name, and so on

    public string TokenString { get; set; } = string.Empty;

    /// <summary>
    /// The instant after which the refresh token is rejected, always with <see cref="DateTimeKind.Utc" />.
    /// </summary>
    /// <remarks>
    /// Convert it for display or expose a <see cref="DateTimeOffset" /> instead: serializing it as a wall-clock
    /// value would drop the UTC marker.
    /// </remarks>
    public DateTime ExpireAt { get; set; }
}