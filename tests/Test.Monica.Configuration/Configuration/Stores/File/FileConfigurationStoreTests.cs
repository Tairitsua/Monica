using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Stores.File;
using Xunit;

namespace Test.Monica.Configuration.Stores.File;

public sealed class FileConfigurationStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"monica-store-tests-{Guid.NewGuid():N}");
    private CancellationToken Token => TestContext.Current.CancellationToken;
    private FileConfigurationStore CreateStore() => new(Options.Create(new ConfigurationFileStoreOptions { RootDirectory = _directory }));

    [Fact]
    public async Task Read_WhenDirectoryIsMissing_ShouldReturnAbsentStateWithoutCreatingIt()
    {
        var store = CreateStore();
        (await store.GetAsync("not-found", Token)).Should().BeNull();
        (await store.GetManyAsync(["one", "two"], Token)).Should().Equal([null, null]);
        (await store.ListSnapshotsAsync(null, null, null, 10, Token)).Should().BeEmpty();
        Directory.Exists(_directory).Should().BeFalse();
    }

    [Fact]
    public async Task SaveAsync_WhenNativeWritersShareAVersion_ShouldAllowOnlyOneCommit()
    {
        var definition = TestConfigurationFactory.Definition();
        var first = CreateStore();
        var second = CreateStore();
        var initial = await first.CommitValueAsync(new() { Definition = definition, ExpectedVersion = 0, Json = """{"WorkerId":1}""" }, Token);
        initial!.DefinitionKey.Should().Be(ConfigurationDefinitionKey.Normalize(definition.DefinitionKey));
        async Task<bool> TrySave(FileConfigurationStore store, int value)
        {
            try
            {
                await store.CommitValueAsync(new() { Definition = definition, ExpectedVersion = initial.Version, Json = $"{{\"WorkerId\":{value}}}" }, Token);
                return true;
            }
            catch (ConfigurationConcurrencyConflictException) { return false; }
        }

        var outcomes = await Task.WhenAll(TrySave(first, 2), TrySave(second, 3));
        outcomes.Count(success => success).Should().Be(1);
        (await first.GetAsync(definition.DefinitionKey.ToLowerInvariant(), Token))!.Version.Should().Be(2);
        var removed = await first.CommitValueAsync(new() { Definition = definition, ExpectedVersion = 2, Json = null }, Token);
        removed!.Version.Should().Be(3);
        (await second.GetAsync(definition.DefinitionKey, Token))!.Json.Should().BeNull();
        var seeded = await second.EnsureCreatedAsync(definition, "{}", Token);
        seeded.Json.Should().BeNull();
        seeded.Version.Should().Be(3);
        (await second.CommitValueAsync(new() { Definition = definition, ExpectedVersion = 3, Json = "{}" }, Token)).Version.Should().Be(4);
    }

    [Fact]
    public async Task CommitAsync_WhenOneItemConflicts_ShouldKeepAllValuesAndAuditUnchanged()
    {
        var store = CreateStore();
        var first = TestConfigurationFactory.Definition() with { DefinitionKey = "one" };
        var second = first with { DefinitionKey = "two" };
        await store.EnsureCreatedAsync(first, """{"WorkerId":1}""", Token);
        await store.EnsureCreatedAsync(second, """{"WorkerId":2}""", Token);
        var group = new ConfigurationMutationGroup { GroupId = "atomic", Label = "Atomic", DefinitionKeys = ["one", "two"], MutationCount = 2 };
        ConfigurationMutationBatchCommitItem Item(ConfigurationDefinition definition, long version) => new()
        {
            SaveRequest = new() { Definition = definition, ExpectedVersion = version, Json = """{"WorkerId":5}""" },
            Histories = [History(definition.DefinitionKey, group.GroupId, DateTimeOffset.UtcNow)]
        };

        var write = () => store.CommitAsync(new ConfigurationMutationBatchCommitRequest
        {
            MutationGroup = group, Items = [Item(first, 1), Item(second, 99)]
        }, Token);
        await write.Should().ThrowAsync<ConfigurationConcurrencyConflictException>();

        (await store.GetAsync("one", Token))!.Json.Should().Be("""{"WorkerId":1}""");
        (await store.GetAsync("two", Token))!.Json.Should().Be("""{"WorkerId":2}""");
        (await store.GetGroupAsync(group.GroupId, Token)).Should().BeNull();
        (await store.QueryHistoryAsync(null, null, null, null, null, Token)).Should().BeEmpty();
    }

    [Fact]
    public async Task QueryHistoryPage_WhenAGroupHasMultipleRows_ShouldKeepTheUnitTogether()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, keys, at) in new[] { ("older", new[] { "one" }, now.AddMinutes(-1)), ("group", new[] { "one", "two" }, now) })
            await store.CommitAsync(new()
            {
                MutationGroup = new() { GroupId = id, Label = id, DefinitionKeys = keys, MutationCount = keys.Length, CreatedTime = at },
                Items = keys.Select(key => new ConfigurationMutationBatchCommitItem
                {
                    SaveRequest = new() { Definition = TestConfigurationFactory.Definition() with { DefinitionKey = key },
                        Json = "{}", ExpectedVersion = id == "group" && key == "one" ? 1 : 0 },
                    Histories = [History(key, id, at)]
                }).ToArray()
            }, Token);

        var first = await store.QueryHistoryPageAsync(new() { PageSize = 1 }, Token);
        first.Items.Should().HaveCount(2).And.OnlyContain(row => row.MutationGroupId == "group");
        first.HasMore.Should().BeTrue();
        var second = await store.QueryHistoryPageAsync(new() { PageSize = 1, Cursor = first.NextCursor }, Token);
        second.Items.Should().ContainSingle(row => row.MutationGroupId == "older");
        second.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task AppendVersion_WhenDocumentWasMissing_ShouldRoundTripNullAndKeepVersionNumbersMonotonic()
    {
        var store = CreateStore();
        var request = new ConfigurationSnapshotWrite
        {
            Definitions = [new() { DefinitionKey = "missing", DisplayName = "Missing", RawJson = null }]
        };
        var first = await store.CaptureStoreSnapshotAsync(request, Token);
        var second = await store.CaptureStoreSnapshotAsync(request, Token);
        (await store.GetSnapshotAsync(first.Summary.SnapshotId, Token))!.Definitions.Should().ContainSingle(document => document.RawJson == null);
        await store.DeleteSnapshotAsync(first.Summary.SnapshotId, Token);
        var third = await store.CaptureStoreSnapshotAsync(request, Token);
        third.Summary.SnapshotId.Should().Be(second.Summary.SnapshotId + 1);
        var deleteLatest = () => store.DeleteSnapshotAsync(third.Summary.SnapshotId, Token, protectLatest: true);
        await deleteLatest.Should().ThrowAsync<InvalidOperationException>();
    }

    private static ConfigurationValueHistory History(string definitionKey, string group, DateTimeOffset time) => new()
    {
        HistoryId = Guid.NewGuid().ToString("N"), DefinitionKey = definitionKey,
        LogicalPath = LogicalPath.FromProperties("WorkerId"),
        NewValue = ConfigurationStoredValue.FromJson("5"), ModifiedTime = time, MutationGroupId = group, Version = 1
    };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
