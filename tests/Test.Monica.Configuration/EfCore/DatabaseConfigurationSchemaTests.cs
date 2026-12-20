using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.Models;
using Xunit;

namespace Test.Monica.Configuration.EfCore;

public sealed partial class DatabaseConfigurationStorePublishTests
{
    [Fact]
    public async Task StoreSchema_WhenMigrated_ShouldContainEightTablesAndPreserveMissingRawVersionDocuments()
    {
        var path = await CreateMigratedDatabaseAsync();
        await using var provider = CreateProvider(path);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        (await CountConfigurationTablesAsync(path)).Should().Be(8);
        db.Model.GetEntityTypes().Select(entity => entity.GetTableName()).Should().Contain("ConfigurationDefinitionPublishers");
        db.Model.GetEntityTypes().Should().OnlyContain(entity => entity.FindProperty("DefinitionIdentity") == null);
        db.Model.GetEntityTypes().Where(entity => entity.FindProperty("DefinitionKey") != null)
            .Should().OnlyContain(entity => entity.FindProperty("DefinitionKey")!.GetMaxLength() == 256);
        var store = Assert.IsAssignableFrom<IConfigurationSnapshotStore>(provider.GetRequiredService<IConfigurationStore>());
        var request = new ConfigurationSnapshotWrite
        {
            Definitions = [new() { DefinitionKey = "Test.Missing", DisplayName = "Missing", TargetSourceKey = "monica:effective", RawJson = null }]
        };
        var ct = TestContext.Current.CancellationToken;
        var first = await store.AppendSnapshotAsync(request, ct);
        var second = await store.AppendSnapshotAsync(request, ct);
        (await store.GetSnapshotAsync(first.Summary.SnapshotId, ct))!.Definitions.Should().ContainSingle(document => document.RawJson == null);
        await store.DeleteSnapshotAsync(first.Summary.SnapshotId, ct);
        var third = await store.AppendSnapshotAsync(request, ct);
        third.Summary.SnapshotId.Should().Be(second.Summary.SnapshotId + 1);
    }
}
