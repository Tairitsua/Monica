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
using Monica.Core.Configuration;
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
        var factory = CreateFactory([typeof(RuntimeOptions)], afterCompose: configuration => configuration.AddJsonFile(path),
            servicesSetup: services => services.AddScoped(_ => TestPermissions.Create(grants.Contains)));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var timeout = LogicalPath.FromProperties("Timeout");
        var source = Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetConfigurationSourcesAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(row => row.DisplayName == "shared.json");
        source.PhysicalPath.Should().BeNull();
        source.SourcePath.Should().BeNull();
        Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetConfigurationSourceInventoriesAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetDefinitionSourceContributionsAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken)).Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetSourceChainAsync(RUNTIME_KEY, timeout, cancellationToken: TestContext.Current.CancellationToken)).Values.Single(row => row.Source.SourceKey == source.SourceKey)
            .Source.Should().Be(source);
        var value = Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, timeout, cancellationToken: TestContext.Current.CancellationToken));
        value.EffectiveSource.Should().Be(source);
        value.DisplayValue.Should().Be("10");

        grants.Add(ConfigurationPermissions.ViewSensitive);
        var privileged = Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetConfigurationSourcesAsync(cancellationToken: TestContext.Current.CancellationToken)).Single(row => row.SourceKey == source.SourceKey);
        privileged.PhysicalPath.Should().Be(path);
        privileged.SourcePath.Should().NotBeNullOrEmpty();
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, timeout, cancellationToken: TestContext.Current.CancellationToken)).EffectiveSource.Should().Be(privileged);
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
        var ordinary = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        ordinary.TargetJson.Should().BeNull();
        var label = ordinary.EffectiveValues.Single(value => value.LogicalPath == LogicalPath.FromProperties("Label"));
        label.IsSensitive.Should().BeTrue();
        label.DisplayValue.Should().BeNull();
        label.SnapshotValue.Should().BeNull();
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, LogicalPath.FromProperties("Visible"), cancellationToken: TestContext.Current.CancellationToken)).DisplayValue.Should().Contain("ordinary");
        (await scope.Resolve<ConfigurationDiagnosticsFacade>().GetDebugViewAsync(cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);
        (await scope.Resolve<ConfigurationDiagnosticsFacade>().GetSourceFileViewAsync("missing", cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);
        (await scope.Resolve<ConfigurationDiagnosticsFacade>().ReloadRuntimeConfigurationAsync(cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);
        (await scope.Resolve<ConfigurationDiagnosticsFacade>().BroadcastReloadAllAsync(cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);
        (await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Visible", "null")), Token)).Status.Should().Be(ResultStatus.Forbidden);
        (await scope.Resolve<ConfigurationDiagnosticsFacade>().PurgeDefinitionAsync(new(RUNTIME_KEY, 0), cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);

        grants.Add(ConfigurationPermissions.ViewSensitive);
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, LogicalPath.FromProperties("Label"), cancellationToken: TestContext.Current.CancellationToken)).DisplayValue.Should().Contain(secret);
        Require(await scope.Resolve<ConfigurationDiagnosticsFacade>().GetDebugViewAsync(cancellationToken: TestContext.Current.CancellationToken)).Should().Contain(secret);
        grants.Clear();
        (await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task Read_WhenNamesAndValuesResembleCredentials_ShouldUseOnlyDeclaredSensitivity()
    {
        HashSet<string> grants = [ConfigurationPermissions.View];
        var factory = CreateFactory([typeof(RestrictedOptions)],
            hostSetup: configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Protected:Password"] = "example",
                ["Protected:Visible"] = "Bearer",
                ["Protected:Labels:Token"] = "ordinary",
                ["Protected:Group:Note"] = "private",
                ["Protected:Unregistered"] = "outside-schema"
            }),
            servicesSetup: services => services.AddScoped(_ => TestPermissions.Create(grants.Contains)));
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ConfigurationFacade>();
        var diagnostics = scope.Resolve<ConfigurationDiagnosticsFacade>();
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, Token));
        ConfigurationEffectiveValue Value(params string[] path) =>
            state.EffectiveValues.Single(value => value.LogicalPath == LogicalPath.FromProperties(path));

        Value("Password").DisplayValue.Should().Be("example");
        Value("Visible").DisplayValue.Should().Be("Bearer");
        Value("Group", "Note").SnapshotValue.Should().BeNull();
        Require(await facade.GetEffectiveValueAsync(RUNTIME_KEY, LogicalPath.Root, Token)).DisplayValue.Should().BeNull();
        var edited = (await scope.Resolve<IOptionsEditor<RestrictedOptions>>().ReadAsync(Token)).Value;
        edited.Password.Should().Be("example");
        edited.Visible.Should().Be("Bearer");
        edited.Labels["Token"].Should().Be("ordinary");
        edited.Group.Should().BeNull();

        var chain = Require(await diagnostics.GetSourceChainAsync(RUNTIME_KEY, LogicalPath.FromProperties("Password"), Token));
        chain.Values.Single(value => value.IsEffective).DisplayValue.Should().Be("example");
        var items = Require(await diagnostics.GetConfigurationSourceInventoriesAsync(Token)).SelectMany(source => source.Items);
        ConfigurationSourceInventoryItem Item(string path) =>
            items.Single(item => item.ConfigurationPath == $"Protected:{path}" && item.IsEffective);
        Item("Password").DisplayValue.Should().Be("example");
        Item("Visible").DisplayValue.Should().Be("Bearer");
        Item("Group:Note").DisplayValue.Should().BeNull();
        Item("Unregistered").IsManagedByMonica.Should().BeFalse();
        Item("Unregistered").DisplayValue.Should().BeNull();
        (await diagnostics.GetDebugEntriesAsync(Token)).Status.Should().Be(ResultStatus.Forbidden);

        grants.Add(ConfigurationPermissions.ViewSensitive);
        var entries = Require(await diagnostics.GetDebugEntriesAsync(Token));
        entries.Single(entry => entry.Path == "Protected:Password").IsSensitive.Should().BeFalse();
        entries.Single(entry => entry.Path == "Protected:Group:Note").IsSensitive.Should().BeTrue();
    }

    [Fact]
    public void History_WhenProjectingChanges_ShouldKeepOnlyKnownUnmarkedValues()
    {
        var registry = new ConfigurationDefinitionRegistry();
        registry.Publish([Scan<RestrictedOptions>()]);
        var row = new ConfigurationValueHistory
        {
            HistoryId = "change", MutationGroupId = "group", DefinitionKey = RUNTIME_KEY,
            LogicalPath = LogicalPath.FromProperties("Password"), ConfigurationPath = "Protected:Password",
            OldValue = ConfigurationStoredValue.FromJson("\"Bearer\""),
            NewValue = ConfigurationStoredValue.FromJson("\"Password=example\"")
        };

        ConfigurationReadProjection.History(row, registry).Should().Be(row);
        foreach (var hidden in new[]
        {
            row with { LogicalPath = LogicalPath.Root },
            row with { LogicalPath = LogicalPath.FromProperties("Label") },
            row with { LogicalPath = LogicalPath.FromProperties("Group", "Note") },
            row with { LogicalPath = LogicalPath.FromProperties("Removed") },
            row with { DefinitionKey = "retired" }
        })
        {
            var projected = ConfigurationReadProjection.History(hidden, registry);
            projected.OldValue.Should().BeNull();
            projected.NewValue.Should().Be(ConfigurationStoredValue.Null);
        }
    }

    [Configuration("Protected", DefinitionKey = RUNTIME_KEY)]
    public sealed class RestrictedOptions
    {
        [OptionSetting(IsSensitive = true)] public string Label { get; set; } = "";
        public string Visible { get; set; } = "ordinary";
        public string? Password { get; set; }
        public Dictionary<string, string> Labels { get; set; } = [];
        [OptionSetting(IsSensitive = true)] public RestrictedGroup? Group { get; set; }
    }

    public sealed class RestrictedGroup
    {
        public string? Note { get; set; }
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenStoredFieldsWereRemoved_ShouldProjectKnownFieldsAndValidateOnlySubmittedUnknownKeys()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)]);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        await store.CommitValueAsync(new()
        {
            Definition = initial.Definition, ExpectedVersion = initial.EffectiveValueVersion ?? 0,
            Json = """{"Timeout":10,"ActiveBeforeEOBT":20,"Items":[{"Name":"A","IsPrimary":false,"ActiveBeforeEOBT":15}]}"""
        }, Token);
        Require(await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationDiagnosticsFacade>().ReloadRuntimeConfigurationAsync(cancellationToken: TestContext.Current.CancellationToken));

        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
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
            var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
            Require(await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "NewFlag", "true", state.EffectiveValueVersion)), Token));
        }

        // Manual mode deliberately uses a different local schema and does not publish its own metadata.
        var older = CreateFactory([typeof(RuntimeOptions)], manual: true);
        await using var oldApp = await older.CreateAsync(cancellationToken: Token);
        using var oldAppFacadeScope = oldApp.Services.CreateScope();
        var oldFacade = oldAppFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var oldStore = oldApp.Services.GetRequiredService<IConfigurationStore>();
        var oldState = Require(await oldFacade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        oldState.TargetJson.Should().NotContain("NewFlag");
        Require(await oldFacade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", "42", oldState.EffectiveValueVersion)), Token));

        var afterScalar = (await oldStore.GetAsync(RUNTIME_KEY, Token))!;
        Require(await oldFacade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Timeout", """{"Timeout":43}""", afterScalar.Version) with { LogicalPath = LogicalPath.Root }), Token));
        var raw = (await oldStore.GetAsync(RUNTIME_KEY, Token))!.Json;
        using var document = JsonDocument.Parse(raw!);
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
            await seedStore.CommitValueAsync(new() { Definition = definition, Json = """{"Timeout":5}""", ExpectedVersion = 0 }, Token);
            var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], manual: true, snapshots: true,
                afterCompose: configuration => configuration.AddEnvironmentVariables(prefix));
            await using var app = await factory.CreateAsync(cancellationToken: Token);
            using var appFacadeScope = app.Services.CreateScope();
            var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
            var store = app.Services.GetRequiredService<IConfigurationStore>();
            var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
            Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "10", state.EffectiveValueVersion)), Token));
            var snapshots = appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>();
            var firstVersion = Require(await snapshots.ListAsync(cancellationToken: Token)).Should().ContainSingle().Which;
            var captured = Require(await snapshots.GetAsync(firstVersion.SnapshotId, Token));
            captured.Definitions.Single(item => Same(item.DefinitionKey, RUNTIME_KEY)).RawJson.Should().Be("""{"Timeout":10}""");
            captured.Definitions.Single(item => Same(item.DefinitionKey, OTHER_KEY)).RawJson.Should().BeNull();
            app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(30);

            state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
            Require(await facade.ApplyMutationGroupAsync(Group(
                Command(RUNTIME_KEY, "Timeout", "20", state.EffectiveValueVersion),
                Command(OTHER_KEY, "Limit", "8", 0)), Token));

            var preview = Require(await snapshots.PreviewRestoreAsync(firstVersion.SnapshotId, Token));
            preview.CanApply.Should().BeTrue();
            preview.Targets.Should().HaveCount(2);
            preview.Targets.Single(item => Same(item.DefinitionKey, RUNTIME_KEY)).TargetRawJson.Should().Be("""{"Timeout":10}""");
        var rollback = Require(await snapshots.RestoreAsync(new() { SnapshotId = firstVersion.SnapshotId, ExpectedVersions = preview.ExpectedVersions }, Token));
            rollback.ApplyResult.Status.Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
            (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Be("""{"Timeout":10}""");
            var removed = await store.GetAsync(OTHER_KEY, Token);
            removed.Should().NotBeNull();
            removed!.Json.Should().BeNull();
            removed.Version.Should().BeGreaterThan(0);
            Require(await facade.GetDefinitionStateAsync(OTHER_KEY, cancellationToken: TestContext.Current.CancellationToken)).IsUnpersisted.Should().BeTrue();
            app.Services.GetRequiredService<IOptionsMonitor<RuntimeOptions>>().CurrentValue.Timeout.Should().Be(30);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenEfStoreVersionConflicts_ShouldRejectEveryDocumentAndExposeStructuredResult()
    {
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], database: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var first = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        var second = Require(await facade.GetDefinitionStateAsync(OTHER_KEY, cancellationToken: TestContext.Current.CancellationToken));
        var before = (await store.GetAsync(RUNTIME_KEY, Token))!;
        await store.CommitValueAsync(new() { Definition = second.Definition, ExpectedVersion = second.EffectiveValueVersion ?? 0, Json = """{"Limit":9}""" }, Token);
        var initialGroups = await store.ListGroupsAsync(null, null, null, Token);
        var result = await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "80", first.EffectiveValueVersion),
            Command(OTHER_KEY, "Limit", "10", second.EffectiveValueVersion)), Token);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.Data!.Outcomes.Should().OnlyContain(outcome => outcome.Status == ConfigurationMutationOutcomeStatus.Failed);
        (await store.GetAsync(RUNTIME_KEY, Token)).Should().BeEquivalentTo(before);
        (await store.QueryHistoryAsync(null, null, null, null, null, Token)).Should().BeEmpty();
        (await store.ListGroupsAsync(null, null, null, Token)).Should().BeEquivalentTo(initialGroups);
    }

    [Fact]
    public async Task Manual_WhenNoPublicationOrDocumentExists_ShouldUseTemporaryDefaultsAndAllowExistingRawEdits()
    {
        var store = CreateStore();
        await store.CommitValueAsync(new() { Definition = Scan<RuntimeOptions>(), ExpectedVersion = 0, Json = """{"Timeout":13}""" }, Token);
        var factory = CreateFactory([typeof(RuntimeOptions), typeof(OtherOptions)], manual: true, snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();

        (await store.GetAsync(OTHER_KEY, Token)).Should().BeNull();
        Require(await facade.GetDefinitionStateAsync(OTHER_KEY, cancellationToken: TestContext.Current.CancellationToken)).IsUnpersisted.Should().BeTrue();
        app.Services.GetRequiredService<IOptions<OtherOptions>>().Value.Limit.Should().Be(7);
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "25", initial.EffectiveValueVersion)), Token));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("25");
        facade.MaintenanceReadOnlyReason.Should().NotBeNullOrWhiteSpace();
        (await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().DeleteAsync(1, Token)).Status.Should().Be(ResultStatus.BadRequest);
        (await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationDiagnosticsFacade>().PurgeDefinitionAsync(new(RUNTIME_KEY, 1), cancellationToken: TestContext.Current.CancellationToken)).Status.Should().Be(ResultStatus.BadRequest);
    }

    [Fact]
    public async Task ApplyMutationGroup_WhenBroadcastFails_ShouldSkipUnrelatedProvidersAndReportOnlyTheNotification()
    {
        var source = new FailingSource();
        var factory = CreateFactory([typeof(RuntimeOptions)], hostSetup: configuration => ((IConfigurationBuilder)configuration).Add(source),
            notifier: new FailingNotifier());
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var initial = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        source.Fail = true;
        var result = Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "77", initial.EffectiveValueVersion)), Token));

        result.Status.Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
        result.PostCommitIssues.Should().OnlyContain(issue => issue.Detail == string.Empty);
        result.PostCommitIssues.Should().ContainSingle(issue => issue.Kind == ConfigurationPostCommitIssueKind.DistributedNotification);
        result.PostCommitIssues.Should().NotContain(issue => issue.Kind == ConfigurationPostCommitIssueKind.LocalReload);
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
        var state = Require(await facade.GetDefinitionStateAsync("phase1.counted", cancellationToken: TestContext.Current.CancellationToken));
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
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        await store.CommitValueAsync(new()
        {
            Definition = state.Definition, ExpectedVersion = state.EffectiveValueVersion ?? 0,
            Json = """{"Items":[{"Name":"A","IsPrimary":false}],"Numbers":[1,2]}"""
        }, Token);
        Require(await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationDiagnosticsFacade>().ReloadRuntimeConfigurationAsync(cancellationToken: TestContext.Current.CancellationToken));
        state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
        var keyedPath = new LogicalPath([new PropertySegment("Items"), new ListItemKeySegment("A"), new PropertySegment("IsPrimary")]);
        var applied = Require(await facade.ApplyMutationGroupAsync(Group(
            Command(RUNTIME_KEY, "Items", "true", state.EffectiveValueVersion) with { LogicalPath = keyedPath },
            Command(RUNTIME_KEY, "Numbers", "[3,4]", state.EffectiveValueVersion)), Token));
        var groupId = applied.MutationGroup!.GroupId;
        var history = Require(await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationHistoryFacade>().GetGroupHistoryAsync(groupId, cancellationToken: TestContext.Current.CancellationToken));
        history.Should().HaveCount(2);
        var preview = Require(await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationHistoryFacade>().PreviewHistoryRollbackAsync(history.Select(row => row.HistoryId).ToArray(), Token));
        preview.CanApply.Should().BeTrue();
        var reversal = Require(await appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationHistoryFacade>().RollbackGroupAsync(groupId, preview.ExpectedVersions, cancellationToken: Token));

        using var raw = JsonDocument.Parse((await store.GetAsync(RUNTIME_KEY, Token))!.Json!);
        raw.RootElement.GetProperty("Items")[0].GetProperty("IsPrimary").GetBoolean().Should().BeFalse();
        raw.RootElement.GetProperty("Numbers").EnumerateArray().Select(value => value.GetInt32()).Should().Equal(1, 2);
        reversal.MutationGroup!.RevertsGroupId.Should().Be(groupId);
        (await store.GetGroupAsync(groupId, Token))!.RevertsGroupId.Should().BeNull();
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
        var state = Require(await facade.GetDefinitionStateAsync(RUNTIME_KEY, cancellationToken: TestContext.Current.CancellationToken));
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
    public async Task RestoreSnapshot_WhenDefinitionWasRetired_ShouldSkipItAndRestoreActiveTargets()
    {
        var factory = CreateFactory([typeof(RuntimeOptions)], snapshots: true);
        await using var app = await factory.CreateAsync(cancellationToken: Token);
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var retired = Scan<OtherOptions>() with { DefinitionKey = "retired" };
        var snapshotStore = app.Services.GetRequiredService<IConfigurationSnapshotStore>();
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "12")), Token));
        var captured = await snapshotStore.CaptureStoreSnapshotAsync(new()
        {
            Definitions =
            [
                new() { DefinitionKey = RUNTIME_KEY, DisplayName = "Runtime", RawJson = """{"Timeout":12}""" },
                new() { DefinitionKey = retired.DefinitionKey, DisplayName = "Retired", RawJson = """{"Limit":9}""" }
            ]
        }, Token);
        Require(await facade.ApplyMutationGroupAsync(Group(Command(RUNTIME_KEY, "Timeout", "13")), Token));
        var preview = Require(await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().PreviewRestoreAsync(captured.Summary.SnapshotId, Token));
        preview.SkippedDefinitionKeys.Should().ContainSingle(key => Same(key, retired.DefinitionKey));
        var result = Require(await appFacadeScope.ServiceProvider.GetRequiredService<IConfigurationSnapshots>().RestoreAsync(
            new() { SnapshotId = captured.Summary.SnapshotId, ExpectedVersions = preview.ExpectedVersions }, Token));
        result.SkippedDefinitionKeys.Should().ContainSingle(key => Same(key, retired.DefinitionKey));
        (await store.GetAsync(RUNTIME_KEY, Token))!.Json.Should().Contain("\"Timeout\":12");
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
    private static ConfigurationDefinition Scan<T>() => new ConfigurationDefinitionScanner().Scan(typeof(T));
    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    private static T Require<T>(Result<T> result)
    {
        result.Status.Should().Be(ResultStatus.Ok, "{0}", result.Message);
        return result.Data!;
    }

    private static ConfigurationMutationGroupApplyRequest Group(params ConfigurationMutationCommand[] commands) =>
        new() { Label = "Runtime contract test", Commands = commands };

    private static ConfigurationMutationCommand Command(string key, string path, string json, long? version = null) =>
        new()
        {
            RequestId = Guid.NewGuid().ToString("N"), DefinitionKey = key, LogicalPath = LogicalPath.FromProperties(path),
            Value = ConfigurationStoredValue.FromJson(json), ExpectedVersion = version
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
