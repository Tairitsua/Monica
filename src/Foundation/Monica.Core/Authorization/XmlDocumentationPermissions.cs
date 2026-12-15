namespace Monica.Modules;

/// <summary>Independent operational permissions for XmlDocumentation.</summary>
public static class XmlDocumentationPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "XmlDocumentation";
    /// <summary>Inspect cached XML documentation and paths.</summary>
    public const string View = "XmlDocumentation.View";
    /// <summary>Evict the host documentation cache.</summary>
    public const string ClearCache = "XmlDocumentation.ClearCache";
}
