namespace Monica.Modules;

/// <summary>Independent operational permissions for AI.</summary>
public static class AIPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "AI";
    /// <summary>Inspect credential-free provider and capability metadata.</summary>
    public const string View = "AI.View";
    /// <summary>Use chat, attachments and caller-partitioned conversation history.</summary>
    public const string Chat = "AI.Chat";
    /// <summary>Configure or probe providers and manage agent capabilities.</summary>
    public const string Manage = "AI.Manage";
}
