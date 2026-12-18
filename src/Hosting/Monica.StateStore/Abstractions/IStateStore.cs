namespace Monica.StateStore.Abstractions;

/// <summary>
/// Stores values by logical key. Each provider owns its physical keys and expiration semantics.
/// </summary>
public interface IStateStore
{
    /// <summary>
    /// Checks whether a key exists, including one whose payload is null.
    /// </summary>
    /// <param name="key">State key</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>True if exists, false otherwise</returns>
    Task<bool> ExistAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get state data by key
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="key">State key</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>State data or null if not found</returns>
    Task<T?> GetStateAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Save state data
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="key">State key</param>
    /// <param name="value">State value</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="ttl">Optional expiration duration. The selected provider owns expiration semantics, including zero-duration handling. Memory treats null as permanent and a supplied zero duration as immediate expiration.</param>
    Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default, TimeSpan? ttl = null);

    /// <summary>
    /// Delete state by key
    /// </summary>
    /// <param name="key">State key</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task DeleteStateAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get multiple states by keys
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="keys">State keys</param>
    /// <param name="removeEmptyValue">Whether to remove empty values from result</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Dictionary of key-value pairs</returns>
    Task<Dictionary<string, T?>> GetBulkStateAsync<T>(IReadOnlyList<string> keys,
        bool removeEmptyValue = true,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete multiple states by keys
    /// </summary>
    /// <param name="keys">State keys</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task DeleteBulkStateAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a value and its opaque version from the same stored entry.
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="key">State key</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The stored value and ETag, or the default value and an empty ETag when absent.</returns>
    Task<(T? Value, string ETag)> GetStateAndETagAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically replaces an existing value only when its current ETag matches exactly.
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="key">State key</param>
    /// <param name="value">State value</param>
    /// <param name="expectedETag">Expected ETag value</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="ttl">Time to live</param>
    /// <returns>The new ETag from this write on success, or <c>(false, null)</c> on conflict or a missing key.</returns>
    /// <remarks>Return the version produced by the write itself. A subsequent read could see a different writer's value.
    /// Callers that only need the outcome can discard the second tuple member. Storage failures propagate.</remarks>
    Task<(bool Success, string? NewETag)> TrySaveStateWithETagAsync<T>(string key, T value, string expectedETag,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null);

    /// <summary>
    /// Atomically creates a value only when the key is absent.
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="key">State key</param>
    /// <param name="value">State value</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="ttl">Time to live</param>
    /// <returns>True if saved (key didn't exist), false if key already exists</returns>
    Task<bool> TrySaveStateIfNotExistsAsync<T>(string key, T value,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null);

    /// <summary>
    /// Scan keys matching a glob pattern
    /// </summary>
    /// <param name="pattern">Glob pattern (e.g., "user:*", "session:*:data")</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of matching keys</returns>
    Task<List<string>> ScanKeysAsync(string pattern, CancellationToken cancellationToken = default);

    /// <summary>
    /// Save multiple states in bulk
    /// </summary>
    /// <typeparam name="T">State data type</typeparam>
    /// <param name="items">List of key-value pairs to save</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="ttl">Time to live for all items</param>
    Task SaveBulkStateAsync<T>(IReadOnlyList<(string Key, T Value)> items,
        CancellationToken cancellationToken = default,
        TimeSpan? ttl = null);

    /// <summary>
    /// Delete state with ETag verification (optimistic locking)
    /// </summary>
    /// <param name="key">State key</param>
    /// <param name="expectedETag">Expected ETag value</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>True only when the entry existed and its ETag matched. Missing keys return false.</returns>
    Task<bool> TryDeleteStateWithETagAsync(string key, string expectedETag,
        CancellationToken cancellationToken = default);
}
