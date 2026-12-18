using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.JsonSerialization.Services;
using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Providers.Memory;
using Monica.StateStore.Redis;
using Monica.Testing.Doubles;
using StackExchange.Redis;
using Xunit;

namespace Test.Monica.StateStore;

public sealed class ConditionalStateTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConditionalWrites_DistinguishMissingKeysFromNullValues(bool distributedDouble)
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        IStateStore store = distributedDouble
            ? new InMemoryDistributedStateStore()
            : new MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance);

        await AssertConditionalWritesAsync(store);
    }

    [Fact]
    [Trait("Category", "ExternalRedis")]
    public async Task RedisConditionalWrites_DistinguishMissingKeysFromNullValues()
    {
        var endpoint = Environment.GetEnvironmentVariable("MONICA_LEASE_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(endpoint)) Assert.Skip("Set MONICA_LEASE_TEST_REDIS to a disposable Redis instance.");
        using var connection = await ConnectionMultiplexer.ConnectAsync(endpoint);
        var store = new RedisStateStore(connection,
            Options.Create(new ModuleRedisStateStoreOption { KeyPrefix = $"conditional-test:{Guid.NewGuid():N}" }),
            new JsonSerializerOptionsProvider(JsonSerializerOptions.Web, DateTimeWireFormat.Iso8601WallClock),
            NullLogger<RedisStateStore>.Instance);

        await AssertConditionalWritesAsync(store);
    }

    private static async Task AssertConditionalWritesAsync(IStateStore store)
    {
        const string key = "item";
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await store.TryDeleteStateWithETagAsync(key, "", ct));
        Assert.False(await store.TryDeleteStateWithETagAsync(key, "0", ct));
        Assert.Equal((false, (string?)null), await store.TrySaveStateWithETagAsync(key, "missing", "0", ct));
        Assert.True(await store.TrySaveStateIfNotExistsAsync<string?>(key, null, ct));
        Assert.True(await store.ExistAsync(key, ct));
        Assert.False(await store.TrySaveStateIfNotExistsAsync(key, "duplicate", ct));

        var (value, version) = await store.GetStateAndETagAsync<string>(key, ct);
        Assert.Null(value);
        Assert.NotEmpty(version);
        Assert.Equal(version, (await store.GetStateAndETagAsync<object>(key, ct)).ETag);

        var (saved, next) = await store.TrySaveStateWithETagAsync(key, "updated", version, ct);
        Assert.True(saved);
        Assert.NotNull(next);
        Assert.NotEqual(version, next);
        Assert.Equal((false, (string?)null), await store.TrySaveStateWithETagAsync(key, "stale", version, ct));
        Assert.False(await store.TryDeleteStateWithETagAsync(key, version, ct));
        Assert.Equal(("updated", next), await store.GetStateAndETagAsync<string>(key, ct));
        Assert.True(await store.TryDeleteStateWithETagAsync(key, next, ct));
        Assert.Equal(string.Empty, (await store.GetStateAndETagAsync<string>(key, ct)).ETag);
    }

    [Fact]
    public async Task DistributedDouble_WhenAnotherWriteWinsDuringSerialization_RejectsStaleReplacement()
    {
        const string key = "item";
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryDistributedStateStore();
        await store.SaveStateAsync(key, "initial", ct);
        var (_, version) = await store.GetStateAndETagAsync<string>(key, ct);

        // A property getter deterministically interleaves a write between snapshot and commit.
        Task? winner = null;
        var competingValue = new WriteOnSerialization(() => winner = store.SaveStateAsync(key, "winner", ct));
        var result = await store.TrySaveStateWithETagAsync(key, competingValue, version, ct);

        Assert.NotNull(winner);
        await winner;
        Assert.Equal((false, (string?)null), result);
        Assert.Equal("winner", await store.GetStateAsync<string>(key, ct));
    }

    private sealed class WriteOnSerialization(Action write)
    {
        public string Value
        {
            get
            {
                write();
                return "stale";
            }
        }
    }
}
