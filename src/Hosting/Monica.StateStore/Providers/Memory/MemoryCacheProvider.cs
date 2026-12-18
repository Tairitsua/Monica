using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;

namespace Monica.StateStore.Providers.Memory;

/// <summary>
/// Stores typed entries in the host memory cache. A conditional write must use the original declared value type.
/// </summary>
public class MemoryCacheProvider(IMemoryCache memoryCache, ILogger<MemoryCacheProvider> logger)
    : IMemoryStateStore, IStateStoreKeyTtlReader
{
    // The provider serializes writes and removals. Reads observe a single published entry without locking.
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, IStateEntry> _keyRegistry = new();

    /// <inheritdoc />
    public virtual Task<bool> ExistAsync(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(memoryCache.TryGetValue(key, out var entry) && entry is IStateEntry);

    /// <inheritdoc />
    public virtual Task<Dictionary<string, T?>> GetBulkStateAsync<T>(IReadOnlyList<string> keys,
        bool removeEmptyValue = true, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, T?>();

        foreach (var key in keys)
        {
            if (memoryCache.TryGetValue(key, out var entry) && entry is IStateEntry {Value: T value})
            {
                result[key] = value;
            }
            else if (!removeEmptyValue)
            {
                result[key] = default;
            }
        }

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public virtual Task<T?> GetStateAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        if (memoryCache.TryGetValue(key, out var entry) && entry is IStateEntry {Value: T value})
        {
            return Task.FromResult<T?>(value);
        }

        return Task.FromResult<T?>(default);
    }

    /// <inheritdoc />
    public virtual Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        Save(key, value, ResolveExpiration(ttl));
        logger.LogDebug("Saved state with key: {Key}", key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task DeleteStateAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (_writeLock) Remove(key);
        logger.LogDebug("Deleted state with key: {Key}", key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task DeleteBulkStateAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
    {
        foreach (var key in keys)
        {
            lock (_writeLock) Remove(key);
        }

        logger.LogDebug("Deleted {Count} states", keys.Count);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task<(T? Value, string ETag)> GetStateAndETagAsync<T>(string key,
        CancellationToken cancellationToken = default)
    {
        memoryCache.TryGetValue(key, out var entry);
        return Task.FromResult<(T?, string)>(entry switch
        {
            StateEntry<T> typed => (typed.Value, typed.ETag),
            IStateEntry { Value: T value } compatible => (value, compatible.ETag),
            IStateEntry { Value: null } empty when default(T) is null => (default, empty.ETag),
            _ => (default, string.Empty)
        });
    }

    /// <inheritdoc />
    public virtual Task<(bool Success, string? NewETag)> TrySaveStateWithETagAsync<T>(string key, T value, string expectedETag,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        lock (_writeLock)
        {
            if (!memoryCache.TryGetValue(key, out var entry) || entry is not StateEntry<T> current)
            {
                logger.LogDebug("Key not found for ETag verification: {Key}", key);
                return Task.FromResult<(bool, string?)>((false, null));
            }

            if (current.ETag != expectedETag)
            {
                logger.LogDebug("ETag mismatch for key: {Key}. Expected: {Expected}, Actual: {Actual}",
                    key, expectedETag, current.ETag);
                return Task.FromResult<(bool, string?)>((false, null));
            }

            var newETag = Publish(key, value, expiresAt, current).ETag;
            logger.LogDebug("Updated state with ETag verification for key: {Key}, NewETag: {ETag}", key, newETag);
            return Task.FromResult<(bool, string?)>((true, newETag));
        }
    }

    /// <inheritdoc />
    public virtual Task<bool> TrySaveStateIfNotExistsAsync<T>(string key, T value,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        lock (_writeLock)
        {
            if (memoryCache.TryGetValue(key, out _))
            {
                logger.LogDebug("Key already exists, cannot save: {Key}", key);
                return Task.FromResult(false);
            }

            Publish(key, value, expiresAt);
            logger.LogDebug("Saved state (if not exists) with key: {Key}", key);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public virtual Task<List<string>> ScanKeysAsync(string pattern, CancellationToken cancellationToken = default)
    {
        var regex = GlobToRegex(pattern);
        var keys = _keyRegistry
            .Where(pair => regex.IsMatch(pair.Key) && memoryCache.TryGetValue(pair.Key, out var entry)
                && ReferenceEquals(entry, pair.Value))
            .Select(pair => pair.Key)
            .ToList();

        logger.LogDebug("Found {Count} keys matching pattern: {Pattern}", keys.Count, pattern);
        return Task.FromResult(keys);
    }

    /// <inheritdoc />
    public virtual Task SaveBulkStateAsync<T>(
        IReadOnlyList<(string Key, T Value)> items,
        CancellationToken cancellationToken = default,
        TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        foreach (var (key, value) in items)
        {
            Save(key, value, expiresAt);
        }

        logger.LogDebug("Saved {Count} states in bulk", items.Count);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<StateStoreKeyTtlSnapshot> GetKeyTtlAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!memoryCache.TryGetValue(key, out var entry) || entry is not IStateEntry stateEntry)
        {
            throw new KeyNotFoundException($"Key not found: {key}");
        }

        return Task.FromResult(CreateTtlSnapshot(stateEntry.ExpiresAt));
    }

    /// <inheritdoc />
    public virtual Task<bool> TryDeleteStateWithETagAsync(
        string key,
        string expectedETag,
        CancellationToken cancellationToken = default)
    {
        lock (_writeLock)
        {
            if (!memoryCache.TryGetValue(key, out var entry) || entry is not IStateEntry current)
            {
                return Task.FromResult(false);
            }

            if (current.ETag != expectedETag)
            {
                logger.LogDebug("ETag mismatch for delete, key: {Key}. Expected: {Expected}, Actual: {Actual}",
                    key, expectedETag, current.ETag);
                return Task.FromResult(false);
            }

            Remove(key);
            logger.LogDebug("Deleted state with ETag for key: {Key}", key);
            return Task.FromResult(true);
        }
    }

    /// <summary>
    /// Convert glob pattern to regex
    /// </summary>
    private static Regex GlobToRegex(string pattern)
    {
        var regexPattern = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return new Regex(regexPattern, RegexOptions.Compiled);
    }

    private static DateTimeOffset? ResolveExpiration(TimeSpan? ttl)
    {
        return ttl.HasValue ? DateTimeOffset.UtcNow.Add(ttl.Value) : null;
    }

    private void Save<T>(string key, T value, DateTimeOffset? expiresAt)
    {
        lock (_writeLock)
        {
            memoryCache.TryGetValue(key, out var current);
            Publish(key, value, expiresAt, current as StateEntry<T>);
        }
    }

    private void Remove(string key)
    {
        _keyRegistry.TryRemove(key, out _);
        memoryCache.Remove(key);
    }

    private StateEntry<T> Publish<T>(string key, T value, DateTimeOffset? expiresAt, StateEntry<T>? current = null)
    {
        var next = current is null
            ? new StateEntry<T>(value, expiresAt: expiresAt)
            : new StateEntry<T>(value, current.Version + 1, expiresAt) { CreatedAt = current.CreatedAt };

        using var entry = memoryCache.CreateEntry(key);
        entry.AbsoluteExpiration = expiresAt;
        entry.RegisterPostEvictionCallback(static (evictedKey, evictedValue, _, state) =>
        {
            var registry = (ConcurrentDictionary<string, IStateEntry>)state!;
            registry.TryRemove(new KeyValuePair<string, IStateEntry>((string)evictedKey, (IStateEntry)evictedValue!));
        }, _keyRegistry);
        entry.Value = next;
        _keyRegistry[key] = next;
        return next;
    }

    private static StateStoreKeyTtlSnapshot CreateTtlSnapshot(DateTimeOffset? expiresAt)
    {
        return expiresAt.HasValue
            ? StateStoreKeyTtlSnapshot.FromRemaining(expiresAt.Value - DateTimeOffset.UtcNow)
            : StateStoreKeyTtlSnapshot.Permanent;
    }
}
