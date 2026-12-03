using Monica.StateStore.Models;

namespace Monica.StateStore.Abstractions;

/// <summary>Exposes the configured destination of a store without performing network I/O or disclosing credentials.</summary>
public interface IStateStoreTargetMetadata
{
    /// <summary>Gets the store's effective destination and literal key prefix.</summary>
    StateStoreTarget GetTarget();
}
