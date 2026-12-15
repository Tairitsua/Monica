namespace Monica.Modules;

/// <summary>Independent operational permissions for RAG.</summary>
public static class RAGPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "RAG";
    /// <summary>Inspect retrieval, chunking, indexing and vector store evidence.</summary>
    public const string View = "RAG.View";
    /// <summary>Configure retrieval, run indexing and maintain vector collections.</summary>
    public const string Manage = "RAG.Manage";
}
