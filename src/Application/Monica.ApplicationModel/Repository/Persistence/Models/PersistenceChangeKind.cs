namespace Monica.Repository.Persistence.Models;

/// <summary>The storage operation captured before audit and soft-delete rewriting.</summary>
public enum PersistenceChangeKind
{
    /// <summary>A newly inserted row.</summary>
    Created,
    /// <summary>An existing row changed.</summary>
    Updated,
    /// <summary>A soft or physical deletion.</summary>
    Deleted
}
