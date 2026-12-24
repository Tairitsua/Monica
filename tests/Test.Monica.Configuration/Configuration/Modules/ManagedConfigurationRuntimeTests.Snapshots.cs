using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.Identity;
using Monica.Core.Results;
using Xunit;

namespace Test.Monica.Configuration.Modules;

public sealed partial class ManagedConfigurationRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_WhenUnchangedReviewedDocumentMoves_ShouldRejectEntireBatch(bool database)
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: database,
            snapshots: true).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var snapshots = scope.Resolve<IConfigurationSnapshots>();
        var baseline = Require(await snapshots.CaptureAsync("Baseline", Token));
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "14")), Token));
        var preview = Require(await snapshots.PreviewRestoreAsync(baseline.SnapshotId, Token));
        Assert.Single(preview.Targets);
        Assert.Equal(2, preview.ExpectedVersions.Count);
        Require(await facade.ApplyMutationGroupAsync(Group(Command(OTHER_KEY, "Limit", "19")), Token));

        var result = await snapshots.RestoreAsync(new()
        {
            SnapshotId = baseline.SnapshotId, ExpectedVersions = preview.ExpectedVersions
        }, Token);
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(14, scope.Resolve<Microsoft.Extensions.Options.IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout);
        Assert.Equal(19, scope.Resolve<Microsoft.Extensions.Options.IOptionsMonitor<OtherOptions>>().CurrentValue.Limit);
        Assert.Equal(3, Require(await snapshots.ListAsync(cancellationToken: Token)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changes_ShouldNotifyOnlyTheChangedEffectiveOptionsOnce(bool database)
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: database)
            .CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var first = scope.Resolve<Microsoft.Extensions.Options.IOptionsMonitor<RuntimeOptions>>();
        var second = scope.Resolve<Microsoft.Extensions.Options.IOptionsMonitor<OtherOptions>>();
        var previous = second.CurrentValue;
        var changed = 0;
        var unrelated = 0;
        using var a = first.OnChange((_, _) => changed++);
        using var b = second.OnChange((_, _) => unrelated++);
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "14")), Token));
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "14")), Token));
        Assert.Equal(1, changed);
        Assert.Equal(0, unrelated);
        Assert.Same(previous, second.CurrentValue);
        Assert.Equal(14, first.CurrentValue.Timeout);
    }

    [Fact]
    public async Task WithoutSnapshots_HistoryRemainsAvailableWithoutSnapshotServices()
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions)]).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        Assert.Null(app.Services.GetService<IConfigurationSnapshotStore>());
        Assert.Null(app.Services.GetService<IConfigurationSnapshots>());
        var facade = scope.Resolve<ConfigurationFacade>();
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "15")), Token));
        Assert.Single(Require(await scope.Resolve<ConfigurationHistoryFacade>().QueryHistoryAsync(cancellationToken: TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualCapture_RecordsCallerAndScopeWithoutCreatingAChange(bool database)
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: database,
            configureSnapshots: options => options.Include = definition => Same(definition.DefinitionKey, RUNTIME_KEY))
            .CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var snapshots = scope.Resolve<IConfigurationSnapshots>();
        var callers = scope.Resolve<CallerPrincipalScope>();
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "19")), Token));
        Assert.Empty(Require(await snapshots.ListAsync(cancellationToken: Token)));
        ConfigurationSnapshotSummary captured;
        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"))))
            captured = Require(await snapshots.CaptureAsync("Before import", Token));
        Assert.Null(captured.MutationGroupId);
        Assert.Equal("alice", captured.ModifierId);
        Assert.Equal("Before import", captured.Reason);
        Assert.Single(Require(await scope.Resolve<ConfigurationHistoryFacade>().QueryHistoryAsync(cancellationToken: TestContext.Current.CancellationToken)));
        var raw = Assert.Single(Require(await snapshots.GetAsync(captured.SnapshotId, Token)).Definitions);
        Assert.True(Same(RUNTIME_KEY, raw.DefinitionKey));
        Assert.Equal(19, JsonDocument.Parse(raw.RawJson!).RootElement.GetProperty("Timeout").GetInt32());

        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "24"),
            Command(OTHER_KEY, "Limit", "32")), Token));
        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "bob")], "test"))))
        {
            var restore = Require(await snapshots.RestoreAsync(new() { SnapshotId = captured.SnapshotId, ExpectedVersions = Require(await snapshots.PreviewRestoreAsync(captured.SnapshotId, Token)).ExpectedVersions, Reason = "Undo" }, Token));
            Assert.Equal("bob", restore.MutationGroup!.ModifierId);
            Assert.Equal("Undo", restore.MutationGroup.Reason);
        }
        Assert.Equal(4, Require(await scope.Resolve<ConfigurationHistoryFacade>().QueryHistoryAsync(cancellationToken: TestContext.Current.CancellationToken)).Count);
        Assert.Equal("32", Require(await facade.GetDefinitionStateAsync(OTHER_KEY, cancellationToken: TestContext.Current.CancellationToken)).EffectiveValues.Single().DisplayValue);
        Assert.True((await snapshots.DeleteAsync(captured.SnapshotId, Token)).IsSuccess());
        Assert.Empty(Require(await snapshots.ListAsync(cancellationToken: Token)));
        Assert.True(Require(await snapshots.CaptureAsync("Next", Token)).SnapshotId > captured.SnapshotId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticCapture_OnlyIncludedChangesTriggerAndEachGroupGetsOneRecoveryPoint(bool database)
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: database,
            configureSnapshots: options =>
            {
                options.Include = definition => Same(definition.DefinitionKey, RUNTIME_KEY);
                options.CaptureOnChange = true;
                options.ProtectLatest = true;
            }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var snapshots = scope.Resolve<IConfigurationSnapshots>();
        Require(await facade.ApplyMutationGroupAsync(Group(Command(OTHER_KEY, "Limit", "15")), Token));
        Assert.Empty(Require(await snapshots.ListAsync(cancellationToken: Token)));
        var saved = Require(await facade.ApplyMutationGroupAsync(Group(Command(OTHER_KEY, "Limit", "23"),
            Command(RUNTIME_KEY, "Timeout", "37")), Token));
        var capture = Assert.Single(Require(await snapshots.ListAsync(cancellationToken: Token)));
        Assert.Equal(saved.MutationGroup!.GroupId, capture.MutationGroupId);
        Assert.Single(capture.DefinitionKeys);
        var record = await scope.Resolve<IConfigurationSnapshotStore>().GetSnapshotByMutationGroupAsync(capture.MutationGroupId!, Token);
        Assert.Equal(capture.SnapshotId, record!.Summary.SnapshotId);
        Assert.Equal(37, JsonDocument.Parse(Assert.Single(record.Definitions).RawJson!).RootElement.GetProperty("Timeout").GetInt32());
        Assert.Equal(ResultStatus.BadRequest, (await snapshots.DeleteAsync(capture.SnapshotId, Token)).Status);
    }

    [Fact]
    public async Task StoreCommit_WhenSnapshotInsertFails_RollsBackDocumentGroupAndHistory()
    {
        await using var app = await CreateFactory([typeof(RuntimeOptions)], database: true, snapshots: true)
            .CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var db = scope.Resolve<ConfigurationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fail_snapshot BEFORE INSERT ON ConfigurationSnapshotDocuments
            BEGIN SELECT RAISE(ABORT, 'Snapshot unavailable'); END;
            """, Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var store = scope.Resolve<IConfigurationStore>();
        var before = await store.GetAsync(RUNTIME_KEY, Token);
        var result = await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "38")), Token);
        Assert.True(result.IsFailure());
        Assert.Equal(before, await store.GetAsync(RUNTIME_KEY, Token));
        Assert.Empty(Require(await scope.Resolve<ConfigurationHistoryFacade>().QueryHistoryAsync(cancellationToken: TestContext.Current.CancellationToken)));
        Assert.Empty(await db.ConfigurationMutationGroups.ToListAsync(Token));
        Assert.Empty(Require(await scope.Resolve<IConfigurationSnapshots>().ListAsync(cancellationToken: Token)));
    }
}
