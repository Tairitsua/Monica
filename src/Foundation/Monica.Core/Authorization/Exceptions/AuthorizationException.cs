namespace Monica.Core.Authorization.Exceptions;

/// <summary>Stops a rejected execution before invoking the operation. Native authorization services still return their normal results.</summary>
public sealed class AuthorizationException(AuthorizationException.ExceptionType type) : Exception($"Authorization failed: {type}")
{
    public ExceptionType Type { get; } = type;

    /// <summary>Transport-independent classification for safe exception projection.</summary>
    public enum ExceptionType { PermissionDenied, NotLogin, AccessTokenExpired, RefreshTokenExpired, TokenException }
}
