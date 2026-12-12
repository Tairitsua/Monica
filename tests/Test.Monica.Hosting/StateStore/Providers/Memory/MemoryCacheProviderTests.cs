using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Monica.StateStore.Providers.Memory;
using Xunit;

namespace Test.Monica.StateStore.Providers.Memory;

public sealed class MemoryCacheProviderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScanKeysAsync_WhenAnOldEvictionArrivesLate_ShouldKeepOnlyTheCurrentRegistration(bool recreate)
    {
        const string key = "item:1";
        var ct = TestContext.Current.CancellationToken;
        using var cache = new DeferredEvictionCache();
        var store = new MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance);
        await store.SaveStateAsync(key, "first", ct);
        var first = cache.DeferEviction();

        if (recreate)
        {
            await store.DeleteStateAsync(key, ct);
            Assert.True(await store.TrySaveStateIfNotExistsAsync(key, "second", ct));
        }
        else
        {
            await store.SaveBulkStateAsync<string>([(key, "second")], ct);
        }

        var second = cache.DeferEviction();
        first(recreate ? EvictionReason.Removed : EvictionReason.Replaced);
        Assert.Equal(key, Assert.Single(await store.ScanKeysAsync("item:*", ct)));

        var updated = await store.TrySaveStateWithETagAsync(key, "third", recreate ? "0" : "1", ct);
        Assert.True(updated.Success);
        Assert.Equal(recreate ? "1" : "2", updated.NewETag);
        var third = cache.DeferEviction();
        second(EvictionReason.Replaced);
        Assert.Equal(key, Assert.Single(await store.ScanKeysAsync("item:*", ct)));

        var registered = Assert.IsType<StateEntry<string>>(cache.Get(key));
        cache.Remove(key);
        Assert.Empty(await store.ScanKeysAsync("*", ct));
        cache.Set(key, new StateEntry<string>("unregistered"));
        Assert.Empty(await store.ScanKeysAsync("*", ct));

        // Reinstalling the exact evicted object cannot revive a registration retired by its callback.
        third(EvictionReason.Removed);
        cache.Set(key, registered);
        Assert.Empty(await store.ScanKeysAsync("*", ct));
    }

    [Fact]
    public async Task TrySaveStateWithETagAsync_WhenReplacingAValue_ShouldPreserveThePreviousEntryAndCreationTime()
    {
        const string key = "item";
        var ct = TestContext.Current.CancellationToken;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance);
        var expiresAt = DateTimeOffset.UtcNow.AddHours(1);
        var original = new StateEntry<string>("first", 4, expiresAt)
        {
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch.AddHours(1)
        };
        cache.Set(key, original);

        var saved = await store.TrySaveStateWithETagAsync(key, "second", "4", ct);
        var replacement = Assert.IsType<StateEntry<string>>(cache.Get(key));

        Assert.True(saved.Success);
        Assert.Equal("5", saved.NewETag);
        Assert.NotSame(original, replacement);
        Assert.Equal("first", original.Value);
        Assert.Equal("4", original.ETag);
        Assert.Equal(DateTimeOffset.UnixEpoch, original.CreatedAt);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddHours(1), original.UpdatedAt);
        Assert.Equal(expiresAt, original.ExpiresAt);
        Assert.Equal(original.CreatedAt, replacement.CreatedAt);
        Assert.True(replacement.UpdatedAt > original.UpdatedAt);
        Assert.Null(replacement.ExpiresAt);
        var (value, etag) = await store.GetStateAndETagAsync<string>(key, ct);
        Assert.Equal("second", value);
        Assert.Equal("5", etag);

        Assert.False(await store.TryDeleteStateWithETagAsync(key, "4", ct));
        Assert.True(await store.TryDeleteStateWithETagAsync(key, "5", ct));
        Assert.Empty(await store.ScanKeysAsync("*", ct));
    }

    [Fact]
    public async Task ScanKeysAsync_WhenEntriesExpireImmediately_ShouldReturnOnlyLiveKeys()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var store = new MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance);
        var ct = TestContext.Current.CancellationToken;

        await store.SaveStateAsync("live", "value", ct);
        await store.SaveBulkStateAsync<int>([("expired", 1)], ct, TimeSpan.Zero);

        Assert.Equal("live", Assert.Single(await store.ScanKeysAsync("*", ct)));
    }

    private sealed class DeferredEvictionCache : IMemoryCache
    {
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private ICacheEntry? _latest;

        public ICacheEntry CreateEntry(object key) => _latest = _cache.CreateEntry(key);
        public bool TryGetValue(object key, out object? value) => _cache.TryGetValue(key, out value);
        public void Remove(object key) => _cache.Remove(key);
        public void Dispose() => _cache.Dispose();

        public Action<EvictionReason> DeferEviction()
        {
            var entry = _latest!;
            var callback = Assert.Single(entry.PostEvictionCallbacks);
            entry.PostEvictionCallbacks.Clear();
            return reason => callback.EvictionCallback!(entry.Key, entry.Value, reason, callback.State);
        }
    }
}
