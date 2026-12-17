namespace Monica.StateStore.Abstractions;

/// <summary>
/// Abstract base class for distributed state store implementations
/// </summary>
public abstract class DistributedStateStoreBase : StateStoreBase, IDistributedStateStore
{
    public abstract Task<Dictionary<string, string>> GetRawBulkStateAsync(IReadOnlyList<string> keys,
        bool removeEmptyValue = true,
        CancellationToken cancellationToken = default);

    public abstract Task<string?> GetRawStateAsync(string key, CancellationToken cancellationToken = default);
}
