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

        var row = Require(await facade.GetHistoryAsync(RUNTIME_KEY, LogicalPath.FromProperties("Timeout"))).First();
        row.ModifierId.Should().Be("alice");
        row.ModifierName.Should().Be("First operator");
        row.Reason.Should().Be("Initial setup");
        var group = Require(await facade.GetMutationGroupAsync(row.MutationGroupId!));
        group.ModifierId.Should().Be("alice");
        var snapshots = scope.Resolve<IConfigurationSnapshots>();
        var firstSnapshot = Assert.Single(Require(await snapshots.ListAsync(cancellationToken: Token)));
        firstSnapshot.MutationGroupId.Should().Be(group.GroupId);
        firstSnapshot.ModifierId.Should().Be("alice");
        firstSnapshot.ModifierName.Should().Be("First operator");
        firstSnapshot.Reason.Should().Be("Initial setup");

        using (callers.Use(Principal("bob", "Second operator")))
        {
            var rollback = Require(await facade.RollbackGroupAsync(group.GroupId, "Undo", Token));
            rollback.MutationGroup!.ModifierId.Should().Be("bob");
            (await editor.ReadAsync(Token)).Value.Timeout.Should().Be(10);
            var changed = Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "60")), Token));
            changed.MutationGroup!.ModifierId.Should().Be("bob");
        }

        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "service")], "test"))))
        {
            var restored = Require(await snapshots.RestoreAsync(new() { SnapshotId = firstSnapshot.SnapshotId }, Token));
            restored.MutationGroup!.ModifierId.Should().Be("service");
            var latest = Assert.Single(Require(await snapshots.ListAsync(limit: 1, cancellationToken: Token)));
            latest.MutationGroupId.Should().Be(restored.MutationGroup.GroupId);
            latest.ModifierId.Should().Be("service");
            (await editor.ReadAsync(Token)).Value.Timeout.Should().Be(42);
        }

        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "spoof")]))))
        {
            var rollback = Require(await facade.RollbackHistoriesAsync([row.HistoryId], "Undo", Token));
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
        var otherSource = first.Revision with { SourceKey = "different" };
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
    public async Task Editor_WhenFileChangesWithoutReload_ShouldUseFreshInputAndPatchOnlyRequestedAliases()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "editor.json");
        await File.WriteAllTextAsync(path, """{"Editor":{"wait":3,"unknown":42}}""", Token);
        var factory = CreateFactory([typeof(EditorOptions)], plan: inputs => inputs
            .AddManagedJsonFile(path, reloadOnChange: false).UseManagedJsonMetadataDirectory(StoreDirectory));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var editor = scope.Resolve<IOptionsEditor<EditorOptions>>();
        var original = await editor.ReadAsync(Token);
        original.Value.Wait.Should().Be(3);
        original.Revision.FileRevision.Should().NotBeNull();
        await File.WriteAllTextAsync(path, """{"Editor":{"wait":6,"unknown":42}}""", Token);
        (await editor.UpdateAsync(original.Revision, e => e.Set(x => x.Wait, 7), "Review", Token))
            .Status.Should().Be(OptionsWriteStatus.Conflict);
        var result = await editor.UpdateAsync(e => e.Set(x => x.Wait, e.Value.Wait + 4), "Recompute", Token);
        result.Status.Should().Be(OptionsWriteStatus.Applied);
        result.RequiresRestart.Should().BeTrue();
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path, Token));
        var section = json.RootElement.GetProperty("Editor");
        section.GetProperty("wait").GetInt32().Should().Be(10);
        section.GetProperty("unknown").GetInt32().Should().Be(42);
        section.TryGetProperty("Endpoints", out _).Should().BeFalse();
        (await editor.UpdateAsync(e => e.Remove(x => x.Wait), "Inherit", Token)).IsSuccess.Should().BeTrue();
        (await editor.ReadAsync(Token)).Value.Wait.Should().Be(2);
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
        public List<Endpoint> Endpoints { get; set; } = [];
    }

    public sealed class Endpoint
    {
        [ConfigurationKeyName("id"), OptionSetting(IsListItemKey = true)] public string Key { get; set; } = "";
        [OptionSetting(IsSensitive = true)] public string? Secret { get; set; }
        public string? Label { get; set; }
    }
}
