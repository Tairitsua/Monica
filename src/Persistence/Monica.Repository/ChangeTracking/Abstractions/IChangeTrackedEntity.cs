namespace Monica.Framework.ChangeTracking.Abstractions;

/// <summary>
/// Marks an entity for change-data generation and change-chain replay.
/// </summary>
public interface IChangeTrackedEntity : IChangeTrackedState
{
}
