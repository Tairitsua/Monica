namespace Monica.Repository.Entity.Abstractions.Auditing;

/// <summary>Exposes the creation timestamp used by repository auditing.</summary>
public interface IHasCreationTime
{
    /// <summary>Gets the recorded creation time.</summary>
    DateTime CreationTime { get; }
}
