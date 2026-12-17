namespace Monica.Repository.Entity.Abstractions.Auditing;

/// <summary>Exposes the last change tracked by repository auditing.</summary>
public interface IHasModificationTime
{
    /// <summary>Gets the latest recorded update time, if any.</summary>
    DateTime? LastModificationTime { get; }
}
