namespace Monica.Repository.Entity.Abstractions;

/// <summary>Opts an entity into version increments by the repository audit setter.</summary>
public interface IHasEntityVersion
{
    /// <summary>Gets the current revision. The audit setter needs a writable property on the entity.</summary>
    int EntityVersion { get; }
}
