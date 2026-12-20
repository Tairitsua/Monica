using Monica.Testing.Authorization;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.EfCore.DbContext;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using Monica.Configuration.Stores.File;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Testing.Persistence;
using Xunit;

namespace Test.Monica.Configuration.Modules;

public sealed partial class ManagedConfigurationRuntimeTests : IDisposable
{
    private const string RUNTIME_KEY = "phase1.runtime";
    private const string OTHER_KEY = "phase1.other";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"monica-managed-runtime-{Guid.NewGuid():N}");
    private CancellationToken Token => TestContext.Current.CancellationToken;
    private string StoreDirectory => Path.Combine(_directory, "store");

    [Fact]
    public async Task GetSources_WhenSensitiveAccessChanges_ShouldProtectPathsAcrossRelatedViews()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "shared.json");
        await File.WriteAllTextAsync(path, """{"Phase1Runtime":{"Timeout":10}}""", Token);
        var grants = new HashSet<string> { ConfigurationPermissions.View };
        var factory = CreateFactory([typeof(RuntimeOptions)], plan: inputs => inputs
            .AddManagedJsonFile(path, reloadOnChange: false)
            .UseManagedJsonMetadataDirectory(StoreDirectory),
            servicesSetup: services => services.AddScoped(_ => TestPermissions.Create(grants.Contains)));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var timeout = LogicalPath.FromProperties("Timeout");
        var source = Require(await facade.GetConfigurationSourcesAsync()).Single(row => row.DisplayName == "shared.json");
        source.PhysicalPath.Should().BeNull();
        source.SourcePath.Should().BeNull();
        Require(await facade.GetConfigurationSourceInventoriesAsync()).Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        Require(await facade.GetDefinitionSourceContributionsAsync(RUNTIME_KEY)).Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        Require(await facade.GetSourceChainAsync(RUNTIME_KEY, timeout)).Values.Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        var value = Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, timeout));
        value.EffectiveSource.Should().Be(source);
        value.DisplayValue.Should().Be("10");

        grants.Add(ConfigurationPermissions.ViewSensitive);
        var privileged = Require(await facade.GetConfigurationSourcesAsync()).Single(row => row.SourceKey == source.SourceKey);
        privileged.PhysicalPath.Should().Be(path);
        privileged.SourcePath.Should().NotBeNullOrEmpty();
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, timeout)).EffectiveSource.Should().Be(privileged);
    }

    [Fact]
    public async Task GetDefinitionState_WhenCallerChanges_ShouldWithholdEverySensitiveRepresentationAndReauthorizeCommands()
    {
        const string secret = "private-value-1937";
        var grants = new HashSet<string> { ConfigurationPermissions.View };
        var factory = CreateFactory([typeof(RestrictedOptions)],
            hostSetup: configuration => configuration["Protected:Label"] = secret,
            servicesSetup: services => services.AddScoped(_ => TestPermissions.Create(grants.Contains)));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var ordinary = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        ordinary.TargetJson.Should().BeNull();
        var label = ordinary.EffectiveValues.Single(value => value.LogicalPath == LogicalPath.FromProperties("Label"));
        label.IsSensitive.Should().BeTrue();
        label.DisplayValue.Should().BeNull();
        label.SnapshotValue.Should().BeNull();
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, LogicalPath.FromProperties("Visible"))).DisplayValue.Should().Contain("ordinary");
        (await facade.GetDebugViewAsync()).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.GetSourceFileViewAsync("missing")).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.ReloadRuntimeConfigurationAsync()).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.BroadcastReloadAllAsync()).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Visible", "null")), Token)).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.PurgeDefinitionAsync(new() { DefinitionKey = RUNTIME_KEY, ExpectedDefinitionRevision = 0 })).Status.Should().Be(ResultStatus.Forbidden);

        grants.Add(ConfigurationPermissions.ViewSensitive);
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, LogicalPath.FromProperties("Label"))).DisplayValue.Should().Contain(secret);
        Require(await facade.GetDebugViewAsync()).Should().Contain(secret);
        grants.Clear();
        (await facade.GetDefinitionStateAsync(RUNTIME_KEY)).Status.Should().Be(ResultStatus.Forbidden);
    }

    [Configuration("Protected", DefinitionKey = RUNTIME_KEY)]
    public sealed class RestrictedOptions
    {
        [OptionSetting(IsSensitive = true)] public string Label { get; set; } = "";
        public string Visible { get; set; } = "ordinary";
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenStoredFieldsWereRemoved_ShouldProjectKnownFieldsAndValidateOnlySubmittedUnknownKeys()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        await store.SaveAsync(new()
        {
            Definition = initial.Definition, ExpectedVersion = initial.EffectiveValueVersion,
            Json = """{"Timeout":10,"ActiveBeforeEOBT":20,"Items":[{"Name":"A","IsPrimary":false,"ActiveBeforeEOBT":15}]}"""
        }, Token);
        Require(await facade.ReloadRuntimeConfigurationAsync());

        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        state.TargetJson.Should().NotContain("ActiveBeforeEOBT");
        state.EffectiveValues.Single(value => value.LogicalPath == LogicalPath.FromProperties("Items"))
            .SnapshotValue!.Json.Should().NotContain("ActiveBeforeEOBT");

        var applied = await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Items", """[{"Name":"A","IsPrimary":true}]""", state.EffectiveValueVersion),
            Command(RUNTIME_KEY, "Timeout", "20", state.EffectiveValueVersion)), Token);
        Require(applied).Status.Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
        var saved = (await store.GetAsync(RUNTIME_KEY, Token))!;
        saved.Json.Should().Contain("\"ActiveBeforeEOBT\":20").And.Contain("\"IsPrimary\":true").And.Contain("\"Timeout\":20");

        var invalidRequest = Group(
            Command(RUNTIME_KEY, "Items", """[{"Name":"A","IsPrimray":false}]""", saved.Version));
        var preview = await facade.PreviewMutationGroupAsync(invalidRequest, Token);
        preview.Status.Should().Be(ResultStatus.Ok);
        preview.Data!.CanApply.Should().BeFalse();
        preview.Data.Issues.Should().ContainSingle(issue => issue.Code == ConfigurationValidationIssueCode.UnknownProperty);
        var rejected = await facade.ApplyMutationGroupAsync(invalidRequest, Token);

        rejected.Status.Should().Be(ResultStatus.BadRequest);
        rejected.Message.Should().Contain("IsPrimray");
        var issue = rejected.Data!.Issues.Should().ContainSingle().Which;
        issue.Code.Should().Be(ConfigurationValidationIssueCode.UnknownProperty);
        issue.LogicalPath.Should().Be(new LogicalPath([new PropertySegment("Items"), new ListIndexSegment(0), new PropertySegment("IsPrimray")]));
        issue.Parameters.PropertyName.Should().Be("IsPrimray");
        (await store.GetAsync(RUNTIME_KEY, Token))!.Version.Should().Be(saved.Version);
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenAnOlderNodeWritesAnUnrelatedField_ShouldKeepNewerSchemaFields()
    {
        var newer = CreateFactory([typeof(NewRuntimeOptions)]);
        await using (var app = await newer.CreateAsync(cancellationToken: Token))
        {
            using var appFacadeScope = app.Services.CreateScope();
            var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
            var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
            Require(await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "NewFlag", "true", state.EffectiveValueVersion)), Token));
        }

        // Manual mode deliberately uses a different local schema and does not publish its own metadata.
        var older = CreateFactory([typeof(RuntimeOptions)], manual: true);
        await using var oldApp = await older.CreateAsync(cancellationToken: Token);
        using var oldAppFacadeScope = oldApp.Services.CreateScope();
        var oldFacade = oldAppFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var oldStore = oldApp.Services.GetRequiredService<IConfigurationStore>();
        var oldState = Require(await oldFacade.GetDefinitionStateAsync(RUNTIME_KEY));
        oldState.TargetJson.Should().NotContain("NewFlag");
        Require(await oldFacade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", "42", oldState.EffectiveValueVersion)), Token));

        var afterScalar = (await oldStore.GetAsync(RUNTIME_KEY, Token))!;
        Require(await oldFacade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", """{"Timeout":43}""", afterScalar.Version) with { LogicalPath = LogicalPath.Root }), Token));
        var raw = (await oldStore.GetAsync(RUNTIME_KEY, Token))!.Json;
        using var document = JsonDocument.Parse(raw);
        document.RootElement.GetProperty("NewFlag").GetBoolean().Should().BeTrue();
        document.RootElement.GetProperty("Timeout").GetInt32().Should().Be(43);
    }

    [Fact]
    public async Task RestoreSnapshot_WhenHigherEnvironmentSourceMasksStore_ShouldRestoreRawJsonAndMissingDocument()
    {
        var prefix = $"MONICA_PHASE1_{Guid.NewGuid():N}_";
        var variable = prefix + "Phase1Runtime__Timeout";
        Environment.SetEnvironmentVariable(variable, "30");
        try
        {
            var seedStore = CreateStore();
            var definition = Scan<RuntimeOptions>();
            await seedStore.SaveAsync(new() { Definition = definition, Json = """{"Timeout":5}""", ExpectedVersion = 0 }, Token);
            var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], manual: true, snapshots: true,
                afterCompose: configuration => configuration.AddEnvironmentVariables(prefix));
            await using var app = await factory.CreateAsync(cancellationToken: Token);
            using var appFacadeScope = app.Services.CreateScope();
            var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
            var store = app.Services.GetRequiredService<IConfigurationStore>();
            var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
            Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "10", state.EffectiveValueVersion)), Token));
            var snapshots = appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>();
            var firstVersion = Require(await snapshots.ListAsync(cancellationToken: Token)).Should().ContainSingle().Which;
            var captured = Require(await snapshots.GetAsync(firstVersion.SnapshotId, Token));
            captured.Definitions.Single(item => Same(item.DefinitionKey, RUNTIME_KEY)).RawJson.Should().Be("""{"Timeout":10}""");
            captured.Definitions.Single(item => Same(item.DefinitionKey, OTHER_KEY)).RawJson.Should().BeNull();
            app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(30);

            state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
            Require(await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "Timeout", "20", state.EffectiveValueVersion),
                Command(OTHER_KEY, "Limit", "8", 0)), Token));

            var preview = Require(await snapshots.PreviewRestoreAsync(firstVersion.SnapshotId, Token));
            preview.CanApply.Should().BeTrue();
            preview.Targets.Should().HaveCount(2);
            preview.Targets.Single(item => Same(item.DefinitionKey, RUNTIME_KEY)).TargetRawJson.Should().Be("""{"Timeout":10}""");
            var rollback = Require(await snapshots.RestoreAsync(new() { SnapshotId = firstVersion.SnapshotId }, Token));
            rollback.ApplyResult.Status.Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
            (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Be("""{"Timeout":10}""");
            (await store.GetAsync(OTHER_KEY, Token)).Should().BeNull();
            Require(await facade.GetDefinitionStateAsync(OTHER_KEY)).IsUnpersisted.Should().BeTrue();
            app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(30);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public async Task AddManagedJsonFile_WhenNoStoreIsExplicit_ShouldUseFileForValuesAndPersistAuditAndRollback()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "managed.json");
        await File.WriteAllTextAsync(path, """{/* operator note */"Phase1Runtime":{"Timeout":10},"Unmanaged":{"Keep":"yes"}}""", Token);
        var metadata = Path.Combine(_directory, ".monica-config");
        Action<MonicaConfigurationInputPlanBuilder> plan = inputs => inputs
            .AddManagedJsonFile(path, optional: false, reloadOnChange: false, configure: source => source.SourceKey = "managed-runtime")
            .UseManagedJsonMetadataDirectory(metadata);
        var factory = CreateFactory([typeof(RuntimeOptions)], snapshots: true, plan: plan);
        long originalVersion;
        await using (var app = await factory.CreateAsync(cancellationToken: Token))
        {
            using var appFacadeScope = app.Services.CreateScope();
            var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
            var store = app.Services.GetRequiredService<IConfigurationStore>();
            var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
            initial.WriteTargetKind.Should().Be(ConfigurationMutationTargetKind.ManagedJsonFile);
            initial.TargetSourceKey.Should().Be("managed-runtime");
            initial.TargetRevision.Should().NotBeNullOrWhiteSpace();
            initial.EffectiveValueVersion.Should().BeNull();
            (await store.GetAsync(RUNTIME_KEY, Token)).Should().BeNull();
            var reloadStatus = Require(await facade.GetRuntimeReloadStatusAsync());
            reloadStatus.EffectiveValueStore.Should().NotBeNull();
            reloadStatus.Definitions.Should().BeEmpty();
            reloadStatus.DriftCount.Should().Be(0);
            var result = Require(await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "Timeout", "11", revision: initial.TargetRevision)), Token));
            result.Outcomes.Single().Result!.NewRevision.Should().NotBe(initial.TargetRevision);
            originalVersion = Require(await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().ListAsync(cancellationToken: Token))[0].SnapshotId;
            var stale = await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "Timeout", "99", revision: initial.TargetRevision)), Token);
            stale.Status.Should().Be(ResultStatus.Conflict);
            var publication = Require(await facade.GetDefinitionPublicationOverviewAsync(RUNTIME_KEY));
            publication.RevisionHistories.Should().ContainSingle();
            publication.PublisherStates.Should().ContainSingle();
            File.Exists(Path.Combine(metadata, "store.json")).Should().BeTrue();
        }

        // The raw historical document remains restorable after the definition changes.
        var newFactory = CreateFactory([typeof(NewRuntimeOptions)], snapshots: true, plan: plan);
        await using var newApp = await newFactory.CreateAsync(cancellationToken: Token);
        using var newAppFacadeScope = newApp.Services.CreateScope();
        var newFacade = newAppFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var updated = Require(await newFacade.GetDefinitionStateAsync(RUNTIME_KEY));
        Require(await newFacade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "21", revision: updated.TargetRevision)), Token));
        var overview = Require(await newFacade.GetDefinitionPublicationOverviewAsync(RUNTIME_KEY));
        overview.RevisionHistories.Should().HaveCount(2);
        overview.RevisionHistories[0].PreviousSchemaJson.Should().NotBeNullOrEmpty();
        overview.RevisionHistories[0].NewSchemaJson.Should().Contain("NewFlag");
        Require(await newAppFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().RestoreAsync(new() { SnapshotId = originalVersion }, Token));
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, Token));
        document.RootElement.GetProperty("Phase1Runtime").GetProperty("Timeout").GetInt32().Should().Be(11);
        document.RootElement.GetProperty("Unmanaged").GetProperty("Keep").GetString().Should().Be("yes");
        (await newApp.Services.GetRequiredService<IConfigurationStore>().GetAsync(RUNTIME_KEY, Token)).Should().BeNull();
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenEfStoreVersionConflicts_ShouldRejectEveryDocumentAndExposeStructuredResult()
    {
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var first = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        var second = Require(await facade.GetDefinitionStateAsync(OTHER_KEY));
        var before = (await store.GetAsync(RUNTIME_KEY, Token))!;
        await store.SaveAsync(new() { Definition = second.Definition, ExpectedVersion = second.EffectiveValueVersion, Json = """{"Limit":9}""" }, Token);

        var result = await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "80", first.EffectiveValueVersion),
            Command(OTHER_KEY, "Limit", "10", second.EffectiveValueVersion)), Token);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.Data!.TargetOutcomes.Should().ContainSingle(target => target.IsConflict);
        (await store.GetAsync(RUNTIME_KEY, Token)).Should().BeEquivalentTo(before);
        (await store.QueryHistoryAsync(null, null, null, null, null, Token)).Should().BeEmpty();
        (await store.ListGroupsAsync(null, null, null, Token)).Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenTargetsAreIndependent_ShouldReportDurablePartialCommit()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "other.json");
        await File.WriteAllTextAsync(path, """{"Phase1Other":{"Limit":7}}""", Token);
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], plan: inputs => inputs
            .UseFileConfigurationStore(options => options.RootDirectory = StoreDirectory)
            .AddManagedJsonFile(path, reloadOnChange: false, configure: source =>
            {
                source.SourceKey = "other-json";
                source.DefinitionKeys = [OTHER_KEY];
            }));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var main = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        var other = Require(await facade.GetDefinitionStateAsync(OTHER_KEY));
        var result = Require(await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", "19", main.EffectiveValueVersion),
            Command(OTHER_KEY, "Limit", "99", revision: other.TargetRevision + "-stale")), Token));

        result.Status.Should().Be(ConfigurationMutationGroupApplyStatus.PartiallyApplied);
        result.TargetOutcomes.Should().HaveCount(2);
        result.TargetOutcomes.Single(target => target.TargetSourceKey == "other-json").IsConflict.Should().BeTrue();
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("\"Timeout\":19");
        (await File.ReadAllTextAsync(path, Token)).Should().Contain("\"Limit\":7");
        (await store.GetGroupAsync(result.MutationGroup!.GroupId, Token))!.MutationCount.Should().Be(1);
    }

    [Fact]
    public async Task Manual_WhenNoPublicationOrDocumentExists_ShouldUseTemporaryDefaultsAndAllowExistingRawEdits()
    {
        var store = CreateStore();
        await store.SaveAsync(new() { Definition = Scan<RuntimeOptions>(), ExpectedVersion = 0, Json = """{"Timeout":13}""" }, Token);
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], manual: true, snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();

        (await store.ListPublishedDefinitionEntriesAsync(Token)).Should().BeEmpty();
        (await store.GetAsync(OTHER_KEY, Token)).Should().BeNull();
        Require(await facade.GetDefinitionStateAsync(OTHER_KEY)).IsUnpersisted.Should().BeTrue();
        app.Services.GetRequiredService<IOptions<OtherOptions>>().Value.Limit.Should().Be(7);
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "25", initial.EffectiveValueVersion)), Token));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("25");
        facade.MaintenanceReadOnlyReason.Should().NotBeNullOrWhiteSpace();
        (await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().DeleteAsync(1, Token)).Status.Should().Be(ResultStatus.BadRequest);
        (await facade.PurgeDefinitionAsync(new() { DefinitionKey = RUNTIME_KEY, ExpectedDefinitionRevision = 1 })).Status.Should().Be(ResultStatus.BadRequest);
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenReloadAndBroadcastFail_ShouldStillReturnAppliedWithPostCommitIssues()
    {
        var source = new FailingSource();
        var factory = CreateFactory([typeof(RuntimeOptions)], hostSetup: configuration => ((IConfigurationBuilder)configuration).Add(source),
            notifier: new FailingNotifier());
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        source.Fail = true;
        var result = Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "77", initial.EffectiveValueVersion)), Token));

        result.Status.Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
        result.PostCommitIssues.Should().OnlyContain(issue => issue.Detail == string.Empty);
        result.PostCommitIssues.Select(issue => issue.Kind).Should().Contain([
            ConfigurationPostCommitIssueKind.LocalReload, ConfigurationPostCommitIssueKind.DistributedNotification]);
        result.Message.Should().Contain("saved");
        (await app.Services.GetRequiredService<IConfigurationStore>().GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("77");
        source.Fail = false;
    }

    [Fact]
    public async Task PreviewAndApply_WhenAnObjectRuleRuns_ShouldValidateEachCandidateOneTime()
    {
        var factory = CreateFactory([typeof(CountedOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var state = Require(await facade.GetDefinitionStateAsync("phase1.counted"));
        CountedOptions.Calls = 0;
        var request = Group(Command("phase1.counted", "Limit", "25", state.EffectiveValueVersion));

        Require(await facade.PreviewMutationGroupAsync(request, Token)).CanApply.Should().BeTrue();
        CountedOptions.Calls.Should().Be(1);

        CountedOptions.Calls = 0;
        Require(await facade.ApplyMutationGroupAsync(request, Token));
        CountedOptions.Calls.Should().Be(1);
    }


    [Fact]
    public async Task RollbackGroup_WhenHistoryContainsKeyedAndUnkeyedLists_ShouldRestoreSelectedOldValues()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        await store.SaveAsync(new()
        {
            Definition = state.Definition, ExpectedVersion = state.EffectiveValueVersion,
            Json = """{"Items":[{"Name":"A","IsPrimary":false}],"Numbers":[1,2]}"""
        }, Token);
        Require(await facade.ReloadRuntimeConfigurationAsync());
        state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        var keyedPath = new LogicalPath([new PropertySegment("Items"), new ListItemKeySegment("A"), new PropertySegment("IsPrimary")]);
        var applied = Require(await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Items", "true", state.EffectiveValueVersion) with { LogicalPath = keyedPath },
            Command(RUNTIME_KEY, "Numbers", "[3,4]", state.EffectiveValueVersion)), Token));
        var groupId = applied.MutationGroup!.GroupId;
        var history = Require(await facade.GetGroupHistoryAsync(groupId));
        history.Should().HaveCount(2);
        var preview = Require(await facade.PreviewHistoryRollbackAsync(history.Select(row => row.HistoryId).ToArray(), Token));
        preview.CanApply.Should().BeTrue();
        Require(await facade.RollbackGroupAsync(groupId, cancellationToken: Token));

        using var raw = JsonDocument.Parse((await store.GetAsync(RUNTIME_KEY, Token))!.Json);
        raw.RootElement.GetProperty("Items")[0].GetProperty("IsPrimary").GetBoolean().Should().BeFalse();
        raw.RootElement.GetProperty("Numbers").EnumerateArray().Select(value => value.GetInt32()).Should().Equal(1, 2);
        (await store.GetGroupAsync(groupId, Token))!.Status.Should().Be(ConfigurationMutationGroupStatus.RolledBack);
    }

    [Fact]
    public async Task ApplyMutation_WhenRemovingOrSettingNullAndEmptyArray_ShouldPreserveTheirDistinctMeanings()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)], hostSetup: configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Phase1Runtime:Tags:0"] = "lower" }));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var monitor = app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>();
        monitor.CurrentValue.Tags.Should().Equal("lower");
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Tags", "[]", state.EffectiveValueVersion)), Token));
        monitor.CurrentValue.Tags.Should().BeEmpty();
        var saved = (await store.GetAsync(RUNTIME_KEY, Token))!;
        saved.Json.Should().Be("""{"Tags":[]}""");
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Tags", "null", saved.Version)), Token));
        monitor.CurrentValue.Tags.Should().BeNull();
        saved = (await store.GetAsync(RUNTIME_KEY, Token))!;
        saved.Json.Should().Be("""{"Tags":null}""");
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Tags", "null", saved.Version)
            with { MutationKind = ConfigurationMutationKind.Remove }), Token));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Be("{}");
        monitor.CurrentValue.Tags.Should().Equal("lower");
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenSeveralDefinitionsShareAJsonFile_ShouldCommitUnderOneRevision()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "shared.json");
        const string initialJson = """{"Phase1Runtime":{"Timeout":10},"Phase1Other":{"Limit":7}}""";
        await File.WriteAllTextAsync(path, initialJson, Token);
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], plan: inputs => inputs
            .AddManagedJsonFile(path, reloadOnChange: false)
            .UseManagedJsonMetadataDirectory(StoreDirectory));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        var other = Require(await facade.GetDefinitionStateAsync(OTHER_KEY));
        initial.TargetRevision.Should().Be(other.TargetRevision);
        var conflict = await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", "15", revision: initial.TargetRevision),
            Command(OTHER_KEY, "Limit", "8", revision: other.TargetRevision + "-stale")), Token);
        conflict.Status.Should().Be(ResultStatus.Conflict);
        (await File.ReadAllTextAsync(path, Token)).Should().Be(initialJson);

        var applied = Require(await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", "15", revision: initial.TargetRevision),
            Command(OTHER_KEY, "Limit", "8", revision: other.TargetRevision)), Token));
        applied.TargetOutcomes.Should().ContainSingle(target => target.Status == ConfigurationMutationOutcomeStatus.Applied);
        applied.Outcomes.Select(outcome => outcome.Result!.NewRevision).Distinct().Should().ContainSingle();
        app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(15);
        app.Services.GetRequiredService<IOptionsMonitor<OtherOptions>>().CurrentValue.Limit.Should().Be(8);
    }

    [Fact]
    public async Task GetOptions_WhenFailFastIsEnabled_ShouldValidateTheActualPostConfiguredInstance()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)], failFast: true,
            servicesSetup: services => services.PostConfigure<RuntimeOptions>(options => options.Timeout = 0));
        await using var app = await factory.CreateAsync(cancellationToken: Token);

        var resolve = () => app.Services.GetRequiredService<IOptions<RuntimeOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage("*Timeout*");
    }

    [Fact]
    public async Task Startup_WhenProvisioningSeedFailsValidation_ShouldLeaveTheTargetUnpersisted()
    {
        Directory.CreateDirectory(_directory);
        var seed = Path.Combine(_directory, "seed.json");
        await File.WriteAllTextAsync(seed, """{"Phase1Runtime":{"Timeout":0}}""", Token);
        var factory = CreateFactory([typeof(RuntimeOptions)], plan: inputs => inputs
            .UseFileConfigurationStore(options => options.RootDirectory = StoreDirectory)
            .AddManagedSeedJsonFile(seed));
        Func<Task> create = async () =>
        {
            await using var app = await factory.CreateAsync(cancellationToken: Token);
        };
        await create.Should().ThrowAsync<Exception>();
        (await CreateStore().GetAsync(RUNTIME_KEY, Token)).Should().BeNull();
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenDefinitionIsPublishedByAnotherProcess_ShouldUsePortableRules()
    {
        var store = CreateStore();
        var definition = Scan<RuntimeOptions>() with { SchemaHash = "audit-only" };
        await store.PublishAsync(ConfigurationDefinitionPublicationBatch.Create(new ConfigurationPublisherIdentity
        {
            PublisherKey = "remote-service", InstanceId = "remote-1", Name = "Remote"
        }, [definition]), Token);
        await store.SaveAsync(new() { Definition = definition, ExpectedVersion = 0, Json = """{"Timeout":5}""" }, Token);
        var factory = CreateFactory([], manual: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY));
        var rejected = await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "0", state.EffectiveValueVersion)), Token);
        rejected.Status.Should().Be(ResultStatus.BadRequest);
        rejected.Data!.Issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.Range);
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "25", state.EffectiveValueVersion)), Token));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("25");
        Require(await facade.GetDefinitionPublishersAsync(Token)).ContainsKey(definition.DefinitionKey).Should().BeTrue();
    }


    [Fact]
    public async Task RestoreSnapshot_WhenDefinitionWasRetired_ShouldSkipItAndRestoreActiveTargets()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)], snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var retired = Scan<OtherOptions>() with { DefinitionKey = "retired" };
        var publisher = new ConfigurationPublisherIdentity { PublisherKey = "retired-owner", InstanceId = "old", Name = "Old" };
        await store.PublishAsync(ConfigurationDefinitionPublicationBatch.Create(publisher, [retired]), Token);
        await store.RetirePublisherAsync(publisher, Token);
        var captured = await app.Services.GetRequiredService<IConfigurationSnapshotStore>().AppendSnapshotAsync(new()
        {
            Definitions =
            [
                new() { DefinitionKey = RUNTIME_KEY, DisplayName = "Runtime", TargetSourceKey = "monica:effective", RawJson = """{"Timeout":12}""" },
                new() { DefinitionKey = retired.DefinitionKey, DisplayName = "Retired", TargetSourceKey = "monica:effective", RawJson = """{"Limit":9}""" }
            ]
        }, Token);
        var preview = Require(await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().PreviewRestoreAsync(captured.Summary.SnapshotId, Token));
        preview.SkippedDefinitionKeys.Should().ContainSingle(key => Same(key, retired.DefinitionKey));
        var result = Require(await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().RestoreAsync(new() { SnapshotId = captured.Summary.SnapshotId }, Token));
        result.SkippedDefinitionKeys.Should().ContainSingle(key => Same(key, retired.DefinitionKey));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Be("""{"Timeout":12}""");
        (await store.GetAsync(retired.DefinitionKey, Token)).Should().BeNull();
    }

    private RuntimeFactory CreateFactory(Type[] definitions, bool manual = false, bool snapshots = false, bool database = false,
        Action<MonicaConfigurationInputPlanBuilder>? plan = null, Action<ConfigurationManager>? afterCompose = null,
        Action<ConfigurationManager>? hostSetup = null, IConfigurationChangeNotifier? notifier = null,
        bool failFast = false, Action<IServiceCollection>? servicesSetup = null,
        Action<ConfigurationSnapshotOptions>? configureSnapshots = null) =>
        new(definitions, plan ?? (inputs =>
        {
            if (database) inputs.UseDbConfigurationStore(options => options.UseSqlite("Data Source=:memory:"));
            else inputs.UseFileConfigurationStore(options => options.RootDirectory = StoreDirectory);
        }), manual, snapshots, database, afterCompose, hostSetup, notifier, failFast, servicesSetup, configureSnapshots);

    private FileConfigurationStore CreateStore() => new(Options.Create(new ConfigurationFileStoreOptions { RootDirectory = StoreDirectory }));
    private static ConfigurationDefinition Scan<T>() => new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher()).Scan(typeof(T));
    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    private static T Require<T>(Result<T> result)
    {
        result.Status.Should().Be(ResultStatus.Ok, "{0}", result.Message);
        return result.Data!;
    }

    private static ConfigurationMutationGroupApplyRequest Group(params ConfigurationMutationCommand[] commands) =>
        new() { Label = "Runtime contract test", Commands = commands };

    private static ConfigurationMutationCommand Command(string key, string path, string json, long? version = null, string? revision = null) =>
        new()
        {
            RequestId = Guid.NewGuid().ToString("N"), DefinitionKey = key, LogicalPath = LogicalPath.FromProperties(path),
            Value = ConfigurationStoredValue.FromJson(json), ExpectedVersion = version, ExpectedRevision = revision
        };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class RuntimeFactory(Type[] definitions, Action<MonicaConfigurationInputPlanBuilder> plan,
        bool manual, bool snapshots, bool database, Action<ConfigurationManager>? afterCompose,
        Action<ConfigurationManager>? hostSetup, IConfigurationChangeNotifier? notifier, bool failFast,
        Action<IServiceCollection>? servicesSetup, Action<ConfigurationSnapshotOptions>? configureSnapshots) : MonicaTestApplicationFactory<RuntimeOptions>
    {
        private ConfigurationManager _configuration = null!;
        protected override Func<Type, bool> FilterDiscoveredType => definitions.Contains;

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            _configuration = builder.Configuration;
            hostSetup?.Invoke(_configuration);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
            if (manual) builder.ConfigureApplication(options => options.AutonomousWork = false);
            var registration = builder.AddConfiguration(MonicaConfigurationInputPlan.Create(plan), options =>
            {
                if (failFast) options.RuntimeValidationBehavior = ConfigurationRuntimeValidationBehavior.FailFast;
            });
            if (configureSnapshots is not null) registration.UseSnapshots(configureSnapshots);
            else if (snapshots) registration.UseSnapshots(options => options.CaptureOnChange = true);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            if (database) services.UseTestDatabase<ConfigurationDbContext>();
            afterCompose?.Invoke(_configuration);
            if (notifier is not null) services.AddSingleton(notifier);
            servicesSetup?.Invoke(services);
        }
    }

    [Configuration("Phase1Runtime", DefinitionKey = RUNTIME_KEY)]
    public class RuntimeOptions
    {
        [Range(1, 1000)] public int Timeout { get; set; } = 10;
        public List<RuntimeItem> Items { get; set; } = [];
        public List<int> Numbers { get; set; } = [];
        public List<string>? Tags { get; set; } = ["default"];
    }

    [Configuration("Phase1Runtime", DefinitionKey = RUNTIME_KEY)]
    public sealed class NewRuntimeOptions : RuntimeOptions
    {
        public bool NewFlag { get; set; }
    }

    public sealed class RuntimeItem
    {
        [OptionSetting(IsListItemKey = true)] public string Name { get; set; } = "";
        public bool IsPrimary { get; set; }
    }

    [Configuration("Phase1Other", DefinitionKey = OTHER_KEY)]
    public sealed class OtherOptions
    {
        public int Limit { get; set; } = 7;
    }

    [Configuration("Phase1Counted", DefinitionKey = "phase1.counted")]
    public sealed class CountedOptions : IValidatableObject
    {
        internal static int Calls;
        public int Limit { get; set; } = 10;
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            Interlocked.Increment(ref Calls);
            return [];
        }
    }

    private sealed class FailingNotifier : IConfigurationChangeNotifier
    {
        public string? Channel => "test";
        public Task NotifyAsync(ConfigurationReloadSignal signal, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("Synthetic delivery failure."));
    }

    private sealed class FailingSource : IConfigurationSource
    {
        public bool Fail { get; set; }
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(this);
        private sealed class Provider(FailingSource source) : ConfigurationProvider
        {
            public override void Load()
            {
                if (source.Fail) throw new IOException("Synthetic reload failure.");
            }
        }
    }
}
