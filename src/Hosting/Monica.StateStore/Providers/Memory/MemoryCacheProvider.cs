using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;

namespace Monica.StateStore.Providers.Memory;

/// <summary>
/// Memory cache based state store implementation
/// </summary>
public class MemoryCacheProvider(IMemoryCache memoryCache, ILogger<MemoryCacheProvider> logger)
    : StateStoreBase(logger), IMemoryStateStore, IStateStoreKeyTtlReader
{
    // The provider serializes writes and removals. Reads observe a single published entry without locking.
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, IStateEntry> _keyRegistry = new();

    public override Task<Dictionary<string, T?>> GetBulkStateAsync<T>(IReadOnlyList<string> keys,
        bool removeEmptyValue = true, CancellationToken cancellationToken = default) where T : default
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

    public override Task<T?> GetStateAsync<T>(string key, CancellationToken cancellationToken = default) where T : default
    {
        if (memoryCache.TryGetValue(key, out var entry) && entry is IStateEntry {Value: T value})
        {
            return Task.FromResult<T?>(value);
        }

        return Task.FromResult<T?>(default);
    }

    public override Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        Save(key, value, ResolveExpiration(ttl));
        Logger.LogDebug("Saved state with key: {Key}", key);
        return Task.CompletedTask;
    }

    public override Task DeleteStateAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (_writeLock) Remove(key);
        Logger.LogDebug("Deleted state with key: {Key}", key);
        return Task.CompletedTask;
    }

    public override Task DeleteBulkStateAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
    {
        foreach (var key in keys)
        {
            lock (_writeLock) Remove(key);
        }

        Logger.LogDebug("Deleted {Count} states", keys.Count);
        return Task.CompletedTask;
    }

    public override Task<(T? Value, string ETag)> GetStateAndETagAsync<T>(string key,
        CancellationToken cancellationToken = default) where T : default
    {
        if (memoryCache.TryGetValue(key, out var entry) && entry is IStateEntry {Value: T value} stateEntry)
        {
            return Task.FromResult<(T?, string)>((value, stateEntry.ETag));
        }

        return Task.FromResult<(T?, string)>((default(T), ""));
    }

    public override Task<(bool Success, string? NewETag)> TrySaveStateWithETagAsync<T>(string key, T value, string expectedETag,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        lock (_writeLock)
        {
            if (!memoryCache.TryGetValue(key, out var entry) || entry is not StateEntry<T> current)
            {
                Logger.LogDebug("Key not found for ETag verification: {Key}", key);
                return Task.FromResult<(bool, string?)>((false, null));
            }

            if (current.ETag != expectedETag)
            {
                Logger.LogDebug("ETag mismatch for key: {Key}. Expected: {Expected}, Actual: {Actual}",
                    key, expectedETag, current.ETag);
                return Task.FromResult<(bool, string?)>((false, null));
            }

            var newETag = Publish(key, value, expiresAt, current).ETag;
            Logger.LogDebug("Updated state with ETag verification for key: {Key}, NewETag: {ETag}", key, newETag);
            return Task.FromResult<(bool, string?)>((true, newETag));
        }
    }

    public override Task<bool> TrySaveStateIfNotExistsAsync<T>(string key, T value,
        CancellationToken cancellationToken = default, TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        lock (_writeLock)
        {
            if (memoryCache.TryGetValue(key, out _))
            {
                Logger.LogDebug("Key already exists, cannot save: {Key}", key);
                return Task.FromResult(false);
            }

            Publish(key, value, expiresAt);
            Logger.LogDebug("Saved state (if not exists) with key: {Key}", key);
            return Task.FromResult(true);
        }
    }

    public override Task<List<string>> ScanKeysAsync(string pattern, CancellationToken cancellationToken = default)
    {
        var regex = GlobToRegex(pattern);
        var keys = _keyRegistry
            .Where(pair => regex.IsMatch(pair.Key) && memoryCache.TryGetValue(pair.Key, out var entry)
                && ReferenceEquals(entry, pair.Value))
            .Select(pair => pair.Key)
            .ToList();

        Logger.LogDebug("Found {Count} keys matching pattern: {Pattern}", keys.Count, pattern);
        return Task.FromResult(keys);
    }

    public override Task SaveBulkStateAsync<T>(
        IReadOnlyList<(string Key, T Value)> items,
        CancellationToken cancellationToken = default,
        TimeSpan? ttl = null)
    {
        var expiresAt = ResolveExpiration(ttl);

        foreach (var (key, value) in items)
        {
            Save(key, value, expiresAt);
        }

        Logger.LogDebug("Saved {Count} states in bulk", items.Count);
        return Task.CompletedTask;
    }

    public Task<StateStoreKeyTtlSnapshot> GetKeyTtlAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!memoryCache.TryGetValue(key, out var entry) || entry is not IStateEntry stateEntry)
        {
            throw new KeyNotFoundException($"Key not found: {key}");
        }

        return Task.FromResult(CreateTtlSnapshot(stateEntry.ExpiresAt));
    }

    public override Task<bool> TryDeleteStateWithETagAsync(
        string key,
        string expectedETag,
        CancellationToken cancellationToken = default)
    {
        lock (_writeLock)
        {
            if (!memoryCache.TryGetValue(key, out var entry) || entry is not IStateEntry current)
            {
                return Task.FromResult(expectedETag == "0" || string.IsNullOrEmpty(expectedETag));
            }

            if (current.ETag != expectedETag)
            {
                Logger.LogDebug("ETag mismatch for delete, key: {Key}. Expected: {Expected}, Actual: {Actual}",
                    key, expectedETag, current.ETag);
                return Task.FromResult(false);
            }

            Remove(key);
            Logger.LogDebug("Deleted state with ETag for key: {Key}", key);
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
