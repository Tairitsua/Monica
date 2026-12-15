namespace Monica.Configuration.Models;

/// <summary>Recognizes conventional credential paths and embedded secrets in addition to explicit schema flags.</summary>
public static class ConfigurationSensitivity
{
    private static readonly HashSet<string> SensitiveSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "pwd",
        "passphrase",
        "secret",
        "clientsecret",
        "apisecret",
        "apikey",
        "accesskey",
        "secretkey",
        "privatekey",
        "signingkey",
        "encryptionkey",
        "connectionstring",
        "connectionstrings",
        "token",
        "accesstoken",
        "refreshtoken",
        "idtoken",
        "jwttoken",
        "bearertoken",
        "authorization",
        "credential",
        "credentials",
        "sharedaccesssignature",
        "sas"
    };

    private static readonly string[] SensitiveSuffixes =
    [
        "password",
        "passphrase",
        "secret",
        "apikey",
        "accesstoken",
        "refreshtoken",
        "idtoken",
        "jwttoken",
        "bearertoken",
        "credential",
        "credentials",
        "connectionstring"
    ];

    private static readonly string[] SensitiveValueMarkers =
    [
        "password=",
        "pwd=",
        "clientsecret=",
        "accountkey=",
        "sharedaccesssignature=",
        "apikey=",
        "access_token=",
        "refresh_token=",
        "bearer "
    ];

    /// <summary>
    /// Determines whether a configuration path conventionally carries a credential or secret.
    /// </summary>
    public static bool IsSensitiveKey(string key)
    {
        var segments = key
            .Split([':', '.', '/', '\\', '[', ']', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize)
            .Where(static segment => segment.Length > 0)
            .ToArray();

        if (segments.Any(segment =>
                SensitiveSegments.Contains(segment)
                || SensitiveSuffixes.Any(suffix => segment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        return segments.Length >= 2
               && segments[^1] == "key"
               && segments[..^1].Any(static segment =>
                   segment is "jwt" or "oauth" or "auth" or "authentication" or "encryption" or "signing" or "api");
    }

    /// <summary>
    /// Identifies credential material embedded in an otherwise ordinary configuration value.
    /// </summary>
    public static bool IsSensitiveValue(string value)
    {
        var normalized = value.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        if (SensitiveValueMarkers.Any(marker =>
                normalized.Contains(marker.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal)))
        {
            return true;
        }

        return value.Contains("-----BEGIN PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase)
               || value.Contains("-----BEGIN RSA PRIVATE KEY-----", StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string value)
    {
        return string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }
}
