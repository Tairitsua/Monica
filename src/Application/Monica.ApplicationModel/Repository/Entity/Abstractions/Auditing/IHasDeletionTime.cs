namespace Monica.Repository.Entity.Abstractions.Auditing;

/// <summary>Adds a deletion timestamp to a soft-deletable entity.</summary>
public interface IHasDeletionTime : IHasSoftDelete
{
    /// <summary>Gets the recorded deletion time, when available.</summary>
    DateTime? DeletionTime { get; }
}
