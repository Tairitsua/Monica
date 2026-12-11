namespace Monica.Configuration.Models;

/// <summary>Defines the shared case-insensitive persistence identity for a configuration definition.</summary>
public static class ConfigurationDefinitionKey
{
    /// <summary>Maximum length of a normalized definition key in both stores.</summary>
    public const int MaxLength = 256;

    /// <summary>Returns the invariant uppercase key used in all configuration stores.</summary>
    public static string Normalize(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > MaxLength)
            throw new ArgumentException($"Configuration definition keys cannot exceed {MaxLength} characters.", nameof(key));
        return key.ToUpperInvariant();
    }
}
