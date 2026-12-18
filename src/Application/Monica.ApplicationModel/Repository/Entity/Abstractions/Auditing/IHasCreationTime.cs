namespace Monica.Repository.Entity.Abstractions.Auditing;

/// <summary>Exposes the creation timestamp used for default resource ordering. This contract does not populate it.</summary>
public interface IHasCreationTime
{
    /// <summary>Gets the recorded creation time.</summary>
    DateTime CreationTime { get; }
}
