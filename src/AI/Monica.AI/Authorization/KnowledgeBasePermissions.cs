namespace Monica.Modules;

/// <summary>Independent operational permissions for KnowledgeBase.</summary>
public static class KnowledgeBasePermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "KnowledgeBase";
    /// <summary>Inspect knowledge collections and document contents.</summary>
    public const string View = "KnowledgeBase.View";
    /// <summary>Maintain collections and import, remove or update documents.</summary>
    public const string Manage = "KnowledgeBase.Manage";
}
