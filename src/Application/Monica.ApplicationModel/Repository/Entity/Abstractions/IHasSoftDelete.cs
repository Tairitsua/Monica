namespace Monica.Repository.Entity.Abstractions;

/// <summary>Exposes the deletion flag used by Monica's soft-delete query filter.</summary>
public interface IHasSoftDelete
{
    /// <summary>When true, the stored row is hidden while the filter is enabled.</summary>
    bool IsDeleted { get; set; }
}
