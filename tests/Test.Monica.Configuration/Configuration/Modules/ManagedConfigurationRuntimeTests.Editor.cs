using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.Configuration;
using Monica.Core.Identity;
using Monica.Modules;
using Monica.Testing.Authorization;
using NSubstitute;
using Xunit;

namespace Test.Monica.Configuration.Modules;

public sealed partial class ManagedConfigurationRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editor_WhenWritingAndRollingBack_ShouldAttributeEveryCommitToItsCaller(bool database)
    {
        var factory = CreateFactory([typeof(RuntimeOptions)], database: database, snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var editor = scope.Resolve<IOptionsEditor<RuntimeOptions>>();
        var facade = scope.Resolve<ConfigurationFacade>();
        var callers = scope.Resolve<CallerPrincipalScope>();
        var store = scope.Resolve<IConfigurationStore>();
        using (callers.Use(Principal("alice", "First operator")))
        {
            var initial = await editor.ReadAsync(Token);
            var result = await editor.UpdateAsync(initial.Revision, edit =>
            {
                edit.Set(x => x.Timeout, 42);
                edit.AddIfMissing(x => x.Items, new RuntimeItem { Name = "a" }).Should().BeTrue();
                edit.AddIfMissing(x => x.Items, new RuntimeItem { Name = "A" }).Should().BeFalse();
            }, "Initial setup", Token);
            result.Status.Should().Be(OptionsWriteStatus.Applied, "{0}", result.Message);
            scope.Resolve<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(42);
            (await store.GetAsync(RUNTIME_KEY, Token))!.LastModifierId.Should().Be("alice");
        }

        var row = Require(await scope.Resolve<ConfigurationHistoryFacade>().GetHistoryAsync(RUNTIME_KEY, LogicalPath.FromProperties("Timeout"), cancellationToken: TestContext.Current.CancellationToken)).First();
        row.ModifierId.Should().Be("alice");
        row.ModifierName.Should().Be("First operator");
        row.Reason.Should().Be("Initial setup");
        var group = Require(await scope.Resolve<ConfigurationHistoryFacade>().GetMutationGroupAsync(row.MutationGroupId!, cancellationToken: TestContext.Current.CancellationToken));
        group.ModifierId.Should().Be("alice");
        var snapshots = scope.Resolve<IConfigurationSnapshots>();
        var firstSnapshot = Assert.Single(Require(await snapshots.ListAsync(cancellationToken: Token)));
        firstSnapshot.MutationGroupId.Should().Be(group.GroupId);
        firstSnapshot.ModifierId.Should().Be("alice");
        firstSnapshot.ModifierName.Should().Be("First operator");
        firstSnapshot.Reason.Should().Be("Initial setup");

        using (callers.Use(Principal("bob", "Second operator")))
        {
            var rollback = Require(await scope.Resolve<ConfigurationHistoryFacade>().RollbackGroupAsync(group.GroupId, (Require(await scope.Resolve<ConfigurationHistoryFacade>().PreviewHistoryRollbackAsync([row.HistoryId], Token))).ExpectedVersions, "Undo", Token));
            rollback.MutationGroup!.ModifierId.Should().Be("bob");
            (await editor.ReadAsync(Token)).Value.Timeout.Should().Be(10);
            var changed = Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "60")), Token));
            changed.MutationGroup!.ModifierId.Should().Be("bob");
        }

        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "service")], "test"))))
        {
            var restored = Require(await snapshots.RestoreAsync(new() { SnapshotId = firstSnapshot.SnapshotId, ExpectedVersions = Require(await snapshots.PreviewRestoreAsync(firstSnapshot.SnapshotId, Token)).ExpectedVersions }, Token));
            restored.MutationGroup!.ModifierId.Should().Be("service");
            var latest = Assert.Single(Require(await snapshots.ListAsync(limit: 1, cancellationToken: Token)));
            latest.MutationGroupId.Should().Be(restored.MutationGroup.GroupId);
            latest.ModifierId.Should().Be("service");
            (await editor.ReadAsync(Token)).Value.Timeout.Should().Be(42);
        }

        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "spoof")]))))
        {
            var rollback = Require(await scope.Resolve<ConfigurationHistoryFacade>().RollbackHistoriesAsync([row.HistoryId], (Require(await scope.Resolve<ConfigurationHistoryFacade>().PreviewHistoryRollbackAsync([row.HistoryId], Token))).ExpectedVersions, "Undo", Token));
            rollback.MutationGroup!.ModifierId.Should().BeNull();
            rollback.MutationGroup.ModifierName.Should().Be("Anonymous");
        }
    }

    [Fact]
    public async Task Editor_InInteractiveScope_ShouldAwaitTheCurrentPrincipalForEachOperation()
    {
        var circuit = Substitute.For<ICircuitPrincipalAccessor>();
        var signIn = new TaskCompletionSource<ClaimsPrincipal>(TaskCreationOptions.RunContinuationsAsynchronously);
        circuit.IsInCircuit.Returns(true);
        circuit.GetPrincipalAsync(Arg.Any<CancellationToken>()).Returns(_ => new ValueTask<ClaimsPrincipal>(signIn.Task));
        var factory = CreateFactory([typeof(RuntimeOptions)], servicesSetup: services => services.AddSingleton(circuit));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var editor = scope.Resolve<IOptionsEditor<RuntimeOptions>>();
        var store = scope.Resolve<IConfigurationStore>();
        var pending = editor.UpdateAsync(edit => edit.Set(x => x.Timeout, 16), "Pending authentication", Token);
        Assert.False(pending.IsCompleted);
        signIn.SetResult(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "123"), new Claim(ClaimTypes.Name, "Alice")], "circuit")));
        Assert.True((await pending).IsSuccess);
        var first = await store.GetAsync(RUNTIME_KEY, Token);
        Assert.Equal("123", first!.LastModifierId);
        Assert.Equal("Alice", first.LastModifierName);

        circuit.GetPrincipalAsync(Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(Principal("456", "Bob")));
        Assert.True((await editor.UpdateAsync(edit => edit.Set(x => x.Timeout, 20), "Next login", Token)).IsSuccess);
        var second = await store.GetAsync(RUNTIME_KEY, Token);
        Assert.Equal("456", second!.LastModifierId);
        Assert.Equal("Bob", second.LastModifierName);
    }

    [Fact]
    public async Task Editor_WhenRegistered_ShouldExcludeStartupTypesAndKeepListKeysStable()
    {
        var factory = CreateFactory([typeof(EditorOptions), typeof(FrozenOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        Assert.Null(scope.ServiceProvider.GetService<IOptionsEditor<FrozenOptions>>());
        var editor = scope.Resolve<IOptionsEditor<EditorOptions>>();
        var first = await editor.ReadAsync(Token);
        var otherSource = first.Revision with { DefinitionKey = "different" };
        Assert.Equal(OptionsWriteStatus.Conflict,
            (await editor.UpdateAsync(otherSource, _ => throw new InvalidOperationException(), "Old target", Token)).Status);
        Assert.True((await editor.UpdateAsync(first.Revision,
            edit => edit.UpsertItem(x => x.Endpoints, new Endpoint { Key = "Primary", Label = "Before" }), "Insert", Token)).IsSuccess);
        var before = await editor.ReadAsync(Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => editor.UpdateAsync(before.Revision, edit =>
        {
            edit.Set(x => x.Wait, 99);
            edit.UpdateItem(x => x.Endpoints, "primary", item => item.Set(x => x.Key, "Other"));
        }, "Invalid rename", Token));
        var unchanged = await editor.ReadAsync(Token);
        Assert.Equal(before.Revision, unchanged.Revision);
        Assert.Equal(before.Value.Wait, unchanged.Value.Wait);

        var updated = await editor.UpdateAsync(before.Revision, edit =>
            edit.UpsertItem(x => x.Endpoints, new Endpoint { Key = "PRIMARY", Label = "After" }), "Replace", Token);
        Assert.True(updated.IsSuccess, updated.Message);
        var item = Assert.Single((await editor.ReadAsync(Token)).Value.Endpoints);
        Assert.Equal("Primary", item.Key);
        Assert.Equal("After", item.Label);
    }

    [Fact]
    public async Task Editor_WhenUnderlyingStoreChanges_ShouldComputeFromObservedTargetAndRejectStaleRevisions()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var editor = scope.Resolve<IOptionsEditor<RuntimeOptions>>();
        var first = await editor.ReadAsync(Token);
        (await editor.UpdateAsync(e => e.Set(x => x.Timeout, 25), "Other writer", Token)).IsSuccess.Should().BeTrue();
        var stale = await editor.UpdateAsync(first.Revision, _ => throw new InvalidOperationException(), "Obsolete", Token);
        stale.Status.Should().Be(OptionsWriteStatus.Conflict);
        var invalid = await editor.UpdateAsync(e => e.Set(x => x.Timeout, 0), "Validate", Token);
        invalid.Status.Should().Be(OptionsWriteStatus.ValidationFailed);
        invalid.Issues.Should().ContainSingle(x => x.Path == "Timeout");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var pending = Task.Run(() => editor.UpdateAsync(e =>
        {
            calls++;
            entered.SetResult();
            resume.Task.WaitAsync(TimeSpan.FromSeconds(15), Token).GetAwaiter().GetResult();
            e.Set(x => x.Timeout, e.Value.Timeout + 1);
        }, "Correction", Token), Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
        try
        {
            await using var writer = app.CreateScope(Token);
            (await writer.Resolve<IOptionsEditor<RuntimeOptions>>()
                .UpdateAsync(e => e.Set(x => x.Timeout, 8), "Operator", Token)).IsSuccess.Should().BeTrue();
        }
        finally { resume.SetResult(); }
        (await pending).Status.Should().Be(OptionsWriteStatus.Conflict);
        calls.Should().Be(1);
        (await editor.ReadAsync(Token)).Value.Timeout.Should().Be(8);
    }

    [Fact]
    public async Task Editor_WhenEditingKeyedItems_ShouldPreserveSecretsCheckPermissionsAndReportCommitWarnings()
    {
        HashSet<string> grants = [ConfigurationPermissions.View, ConfigurationPermissions.Edit];
        var factory = CreateFactory([typeof(EditorOptions)], notifier: new FailingNotifier(),
            servicesSetup: services => services.AddScoped(_ => TestPermissions.Create(grants.Contains)));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var editor = scope.Resolve<IOptionsEditor<EditorOptions>>();
        var saved = await editor.UpdateAsync(e => e.AddIfMissing(x => x.Endpoints,
            new Endpoint { Key = "public", Secret = "sensitive" }), "Add", Token);
        saved.Status.Should().Be(OptionsWriteStatus.Applied, "{0}", saved.Message);
        saved.Warnings.Should().NotBeEmpty();
        saved.Impact.Should().Be(ConfigurationChangeImpact.NeedsReview);
        var masked = await editor.ReadAsync(Token);
        masked.Value.Endpoints.Single().Secret.Should().BeNull();
        var changed = await editor.UpdateAsync(masked.Revision, e => e.UpdateItem(x => x.Endpoints, "public",
            item => item.Set(x => x.Label, "renamed")), "Rename", Token);
        changed.IsSuccess.Should().BeTrue();
        grants.Add(ConfigurationPermissions.ViewSensitive);
        var current = (await editor.ReadAsync(Token)).Value.Endpoints.Single();
        current.Secret.Should().Be("sensitive");
        current.Label.Should().Be("renamed");
        (await editor.UpdateAsync(e => e.AddIfMissing(x => x.Endpoints, new Endpoint { Key = "PUBLIC" }), "Keep", Token))
            .Status.Should().Be(OptionsWriteStatus.Unchanged);
        (await editor.UpdateAsync(e => e.RemoveItem(x => x.Endpoints, "public"), "Delete", Token)).IsSuccess.Should().BeTrue();
        (await editor.ReadAsync(Token)).Value.Endpoints.Should().BeEmpty();
        grants.Remove(ConfigurationPermissions.Edit);
        (await editor.UpdateAsync(_ => throw new InvalidOperationException(), "Rejected", Token))
            .Status.Should().Be(OptionsWriteStatus.Forbidden);
        grants.Clear();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => editor.ReadAsync(Token));
    }

    private static ClaimsPrincipal Principal(string id, string name) =>
        new(new ClaimsIdentity([new Claim("uid", id), new Claim(ClaimTypes.Name, name)], "test"));

    [Fact]
    public async Task Impact_UsesTheSubmittedScopeForPreviewCommitTypedEditingAndRollback()
    {
        var factory = CreateFactory([typeof(EditorOptions)], snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var editor = scope.Resolve<IOptionsEditor<EditorOptions>>();
        var history = scope.Resolve<ConfigurationHistoryFacade>();
        var snapshots = scope.Resolve<IConfigurationSnapshots>();

        var live = Command("editor", "live", "5");
        var review = Command("editor", "Endpoints", "[]");
        var restart = Command("editor", "wait", "7");
        Assert.Null(Require(await facade.PreviewMutationGroupAsync(Group(), Token)).Impact);
        Assert.Null(Require(await facade.PreviewMutationGroupAsync(Group(Command("editor", "wait", "-1")), Token)).Impact);
        Assert.Equal(ConfigurationChangeImpact.OnlineReloadable,
            Require(await facade.PreviewMutationGroupAsync(Group(live), Token)).Impact);
        Assert.Equal(ConfigurationChangeImpact.NeedsReview,
            Require(await facade.PreviewMutationGroupAsync(Group(review, live), Token)).Impact);
        var group = Group(live, restart, review);
        var preview = Require(await facade.PreviewMutationGroupAsync(group, Token));
        var applied = Require(await facade.ApplyMutationGroupAsync(group, Token));
        Assert.Equal(ConfigurationChangeImpact.RestartRequired, preview.Impact);
        Assert.Equal(preview.Impact, applied.Impact);
        Assert.Equal([ConfigurationChangeImpact.OnlineReloadable, ConfigurationChangeImpact.RestartRequired,
            ConfigurationChangeImpact.NeedsReview], applied.Outcomes.Select(item => item.Result!.Impact));
        var snapshot = Assert.Single(Require(await snapshots.ListAsync(cancellationToken: Token)));
        var change = await editor.UpdateAsync(e => e.Set(x => x.Live, 9), "Online field only", Token);
        Assert.Equal(ConfigurationChangeImpact.OnlineReloadable, change.Impact);
        var row = Require(await history.GetHistoryAsync("editor", LogicalPath.FromProperties("Live"), cancellationToken: Token)).First();
        var undo = Require(await history.PreviewHistoryRollbackAsync([row.HistoryId], Token));
        Assert.Equal(ConfigurationChangeImpact.OnlineReloadable, undo.Impact);
        var rolledBack = Require(await history.RollbackGroupAsync(row.MutationGroupId!, undo.ExpectedVersions, "Undo", Token));
        Assert.Equal(undo.Impact, rolledBack.Impact);

        var mixed = await editor.UpdateAsync(e =>
        {
            e.Set(x => x.Wait, 8);
            e.Set(x => x.Live, 10);
        }, "Both fields", Token);
        Assert.Equal(ConfigurationChangeImpact.RestartRequired, mixed.Impact);
        Assert.Null((await editor.UpdateAsync(_ => { }, "Nothing", Token)).Impact);
        await editor.UpdateAsync(e => e.Set(x => x.Wait, 7), "Restore restart-only field", Token);
        // Only Live differs, but snapshot restore writes the whole document.
        var restore = Require(await snapshots.PreviewRestoreAsync(snapshot.SnapshotId, Token));
        Assert.Equal(ConfigurationChangeImpact.RestartRequired, restore.Impact);
        var restored = Require(await snapshots.RestoreAsync(new()
        {
            SnapshotId = snapshot.SnapshotId, ExpectedVersions = restore.ExpectedVersions
        }, Token));
        Assert.Equal(restore.Impact, restored.ApplyResult.Impact);
        Assert.Null(Require(await snapshots.PreviewRestoreAsync(snapshot.SnapshotId, Token)).Impact);
    }

    [Configuration("Frozen", Kind = ConfigurationKind.Startup)]
    public sealed class FrozenOptions
    {
        public int Port { get; set; } = 1234;
    }

    [Configuration("Editor", DefinitionKey = "editor")]
    public sealed class EditorOptions
    {
        [ConfigurationKeyName("wait"), Range(1, 100), OptionSetting(ReloadBehavior = ConfigurationReloadBehavior.RequiresRestart)]
        public int Wait { get; set; } = 2;
        [OptionSetting(ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
        public int Live { get; set; }
        public List<Endpoint> Endpoints { get; set; } = [];
    }

    public sealed class Endpoint
    {
        [ConfigurationKeyName("id"), OptionSetting(IsListItemKey = true)] public string Key { get; set; } = "";
        [OptionSetting(IsSensitive = true)] public string? Secret { get; set; }
        public string? Label { get; set; }
    }
}
