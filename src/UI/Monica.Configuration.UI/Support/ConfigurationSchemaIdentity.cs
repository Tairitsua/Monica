namespace Monica.Configuration.UI.Support;

internal static class ConfigurationSchemaIdentity
{
    internal static string ShortHash(string hash) => hash.Length > 24 ? $"{hash[..14]}…{hash[^8..]}" : hash;
}
