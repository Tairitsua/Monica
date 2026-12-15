namespace Monica.Modules;

/// <summary>Operational permissions for Markdown.</summary>
public static class MarkdownPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Markdown";

    /// <summary>Browse, search and refresh registered documents and read their local assets.</summary>
    public const string View = "Markdown.View";
}
