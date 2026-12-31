using Monica.Core.Configuration;
using System.Linq.Expressions;
using Xunit;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.AgentCapabilities.State;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;
using NSubstitute.Extensions;

namespace Test.Monica.AI.UI.AgentCapabilities.State;

public sealed class AgentCapabilityAdministrationStateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("monica-capability-ui-").FullName;

    [Theory]
    [InlineData(AgentCapabilityKind.Skill)]
    [InlineData(AgentCapabilityKind.Mcp)]
    public async Task LoadAsync_ShouldScopeSelectionAndCommandsToTheActiveCatalog(AgentCapabilityKind kind)
    {
        await using var scenario = await CreateScenarioAsync(kind);
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();

        var skillCatalog = kind == AgentCapabilityKind.Skill;
        state.Entries.Should().BeSameAs(skillCatalog ? scenario.Initial.Skills : scenario.Initial.McpEntries);
        if (!skillCatalog) state.Management!.Skills.Should().BeEmpty();

        var foreign = skillCatalog ? scenario.Initial.McpEntries[0] : scenario.Initial.Skills[0];
        (await state.SetEntryEnabledAsync(foreign, false)).Persisted.Should().BeFalse();
        await scenario.Service.DidNotReceive().SetEntryEnabledAsync(Arg.Any<AgentCapabilityKind>(), Arg.Any<string>(),
            Arg.Any<bool>(), Arg.Any<OptionsRevision?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadAndReloadAsync_WhenSnapshotIsWarm_ShouldOnlyInvalidateOnExplicitReload()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        scenario.RecordProbe(scenario.Initial.McpEntries[0]);
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        scenario.Probes.Mcp.Should().ContainSingle();
        await scenario.Service.Received(2).GetManagementInfoAsync(Arg.Any<CancellationToken>());
        await scenario.Service.DidNotReceive().RefreshAsync(Arg.Any<CancellationToken>());

        var refreshed = scenario.Initial with { AreMcpToolsEnabled = false };
        scenario.Service.RefreshAsync(Arg.Any<CancellationToken>()).Returns(refreshed);
        (await state.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        state.Management.Should().BeEquivalentTo(refreshed with { AreSkillsEnabled = false, Skills = [] });
        state.IsStale.Should().BeFalse();
        scenario.Probes.Mcp.Should().BeEmpty();
        await scenario.Service.Received(1).RefreshAsync(Arg.Any<CancellationToken>());
        await scenario.Service.Received(2).GetManagementInfoAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReloadAsync_WhenDiscoveryFails_ShouldEvictOldProbeAndRetainSnapshot()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var loaded = state.Management;
        var capturedAt = state.CapturedAt;
        scenario.RecordProbe(scenario.Initial.McpEntries[0]);
        scenario.Service.RefreshAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            Task.FromException<AgentCapabilityManagementInfo>(new InvalidDataException("Discovery failed: header-secret")));

        (await state.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeFalse();

        state.Management.Should().BeSameAs(loaded);
        state.CapturedAt.Should().Be(capturedAt);
        state.IsStale.Should().BeTrue();
        state.Error.Should().NotBeNullOrWhiteSpace().And.NotContain("header-secret");
        scenario.Probes.Mcp.Should().BeEmpty();
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("entry")]
    [InlineData("save")]
    [InlineData("delete")]
    public async Task Mutation_WhenPersistedButReadbackFails_ShouldReturnWarningAndRetainStaleSnapshot(string command)
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var loaded = state.Management;
        var capturedAt = state.CapturedAt;
        var entry = (McpCapabilityEntry)scenario.Initial.McpEntries[0];
        var affected = entry;
        scenario.RecordProbe(affected);
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            Task.FromException<AgentCapabilityManagementInfo>(new InvalidDataException("Readback failed: header-secret")));

        var outcome = command switch
        {
            "catalog" => await state.SetCatalogEnabledAsync(false),
            "entry" => await state.SetEntryEnabledAsync(entry, false),
            "save" => await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry),
                entry.ExternalProfile! with { Description = "Updated" }, TestContext.Current.CancellationToken),
            "delete" => await state.DeleteExternalProfileAsync(entry),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedButRefreshFailed);
        outcome.Persisted.Should().BeTrue();
        outcome.Error.Should().BeNull();
        outcome.Warning.Should().Be("Capabilities:Administration:SavedRefreshFailed");
        state.Management.Should().BeSameAs(loaded);
        state.CapturedAt.Should().Be(capturedAt);
        state.IsStale.Should().BeTrue();
        state.IsBusy.Should().BeFalse();
        state.Error.Should().NotBeNullOrWhiteSpace().And.NotContain("header-secret");
        state.Probe(affected.Key).Should().BeNull();
        scenario.Probes.Mcp.Should().BeEmpty();
        await scenario.Service.Received(2).GetManagementInfoAsync(Arg.Any<CancellationToken>());
        await scenario.Service.DidNotReceive().RefreshAsync(Arg.Any<CancellationToken>());
        switch (command)
        {
            case "catalog":
                await scenario.Service.Received(1).SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, Arg.Any<OptionsRevision?>(), Arg.Any<CancellationToken>());
                break;
            case "entry":
                await scenario.Service.Received(1).SetEntryEnabledAsync(AgentCapabilityKind.Mcp, entry.Name, false, Arg.Any<OptionsRevision?>(), Arg.Any<CancellationToken>());
                break;
            case "save":
                scenario.Edit.Received(1).UpsertItem(Arg.Any<Expression<Func<OptionsMcpClients, IEnumerable<McpClientSettings>>>>(),
                    Arg.Is<McpClientSettings>(profile => profile.Description == "Updated"));
                break;
            case "delete":
                scenario.Edit.Received(1).RemoveItem(Arg.Any<Expression<Func<OptionsMcpClients, IEnumerable<McpClientSettings>>>>(), entry.Name);
                await scenario.Service.Received(1).RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, entry.Name, Arg.Any<CancellationToken>());
                break;
        }

        var recovered = scenario.Initial with { Revision = scenario.Initial.Revision + 1 };
        scenario.Service.RefreshAsync(Arg.Any<CancellationToken>()).Returns(recovered);
        (await state.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        state.Management.Should().BeEquivalentTo(recovered with { AreSkillsEnabled = false, Skills = [] });
        state.IsStale.Should().BeFalse();
        state.Error.Should().BeNull();
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenWriteFails_ShouldReturnWriteErrorWithoutReadbackOrProbeEviction()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var loaded = state.Management;
        var entry = (McpCapabilityEntry)scenario.Initial.McpEntries[0];
        var draft = entry.ExternalProfile! with { Description = "Updated" };
        scenario.RecordProbe(entry);
        scenario.Store.UpdateAsync(scenario.Initial.ProfileRevision!, Arg.Any<Action<IOptionsEdit<OptionsMcpClients>>>(),
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<OptionsWriteResult>(new InvalidDataException("Store failed: header-secret")));

        var outcome = await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry), draft, TestContext.Current.CancellationToken);

        outcome.Persisted.Should().BeFalse();
        outcome.Status.Should().Be(CapabilityMutationStatus.WriteFailed);
        outcome.Error.Should().NotBeNullOrWhiteSpace().And.NotContain("header-secret");
        outcome.Warning.Should().BeNull();
        state.Management.Should().BeSameAs(loaded);
        state.IsStale.Should().BeFalse();
        state.Probe(entry.Key).Should().NotBeNull();
        draft.Description.Should().Be("Updated");
        await scenario.Service.Received(1).GetManagementInfoAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenReadbackSucceedsAtSameRevision_ShouldAdoptSnapshotAndEvictAffectedProbe()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var entry = (McpCapabilityEntry)scenario.Initial.McpEntries[0];
        var sibling = scenario.Initial.McpEntries[1];
        scenario.RecordProbe(entry);
        scenario.RecordProbe(sibling);
        var capturedAt = state.CapturedAt;
        var draft = entry.ExternalProfile! with { Description = "Updated" };
        var updated = scenario.Initial with { McpEntries = [External(draft), sibling] };
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(updated);

        var outcome = await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry), draft, TestContext.Current.CancellationToken);

        outcome.Status.Should().Be(CapabilityMutationStatus.Saved);
        outcome.Error.Should().BeNull();
        outcome.Warning.Should().BeNull();
        state.Management.Should().BeEquivalentTo(updated with { AreSkillsEnabled = false, Skills = [] });
        state.CapturedAt.Should().BeOnOrAfter(capturedAt!.Value);
        state.IsStale.Should().BeFalse();
        state.Error.Should().BeNull();
        state.Probe(entry.Key).Should().BeNull();
        state.Probe(sibling.Key).Should().NotBeNull();
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenCallerCancelsAfterWrite_ShouldStillReportPersistence()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var entry = (McpCapabilityEntry)scenario.Initial.McpEntries[0];
        scenario.RecordProbe(entry);
        using var cancellation = new CancellationTokenSource();
        scenario.Store.UpdateAsync(scenario.Initial.ProfileRevision!, Arg.Any<Action<IOptionsEdit<OptionsMcpClients>>>(),
                Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<Action<IOptionsEdit<OptionsMcpClients>>>()(scenario.Edit);
                cancellation.Cancel();
                return new OptionsWriteResult(OptionsWriteStatus.Applied);
            });

        var outcome = await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry), entry.ExternalProfile! with { Description = "Updated" }, cancellation.Token);

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedButRefreshFailed);
        outcome.Persisted.Should().BeTrue();
        state.IsStale.Should().BeTrue();
        state.Probe(entry.Key).Should().BeNull();
    }

    [Fact]
    public async Task SetCatalogEnabledAsync_WhenReloadNeedsReview_ShouldSurfaceASafeWarningAfterSave()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        scenario.Service.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, Arg.Any<OptionsRevision?>(), Arg.Any<CancellationToken>())
            .Returns(new OptionsWriteResult(OptionsWriteStatus.Applied) { Warnings = ["Internal: header-secret"] });

        var outcome = await state.SetCatalogEnabledAsync(false);

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedWithWarning);
        outcome.Warning.Should().Be("Capabilities:Administration:SavedNeedsReview");
    }

    [Fact]
    public async Task DeleteExternalProfileAsync_WhenOverrideCleanupFailsButReadbackSucceeds_ShouldReportWarning()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var entry = (McpCapabilityEntry)scenario.Initial.McpEntries[0];
        scenario.RecordProbe(entry);
        scenario.Service.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, entry.Name, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<OptionsWriteResult>(new IOException("Override store unavailable.")));
        var after = scenario.Initial with { McpEntries = [scenario.Initial.McpEntries[1]] };
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(after);

        var outcome = await state.DeleteExternalProfileAsync(entry);

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedWithWarning);
        outcome.Warning.Should().Be("Capabilities:Administration:DeletedNeedsReview");
        outcome.Error.Should().BeNull();
        state.Management.Should().BeEquivalentTo(after with { AreSkillsEnabled = false, Skills = [] });
        state.IsStale.Should().BeFalse();
        state.Probe(entry.Key).Should().BeNull();
    }

    private async Task<Scenario> CreateScenarioAsync(AgentCapabilityKind kind = AgentCapabilityKind.Mcp)
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = new ExternalMcpClientProfile
        {
            Name = "external", Description = "External example", Endpoint = "https://example.invalid/mcp",
            Headers = new() { ["X-Key"] = "header-secret" }
        };
        var skill = new AgentCapabilityEntryInfo(AgentCapabilityKind.Skill, "skill", "Skill", "Skill example",
            null, null, [], true, true, true, null, [], []);
        var publication = new McpCapabilityEntry("project", "Host publication", McpCatalogSourceKind.Publication,
            false, true, true, McpCapabilityMessageCode.DisabledReason.NotAgentTool, []);
        var initial = new AgentCapabilityManagementInfo(true, true, 4, [skill], [External(profile), publication], [])
        {
            ProfileRevision = new("Monica.AI.McpClients", 1),
            CapabilityRevision = new("Monica.AI.Capabilities", 1)
        };
        var service = Substitute.For<IAgentCapabilityService>();
        service.ReturnsForAll(Task.FromResult(new OptionsWriteResult(OptionsWriteStatus.Applied)));
        service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(initial);
        var store = Substitute.For<IOptionsEditor<OptionsMcpClients>>();
        var edit = Substitute.For<IOptionsEdit<OptionsMcpClients>>();
        edit.Value.Returns(new OptionsMcpClients
        {
            Profiles = [new McpClientSettings
            {
                Name = profile.Name, Description = profile.Description, Endpoint = profile.Endpoint
            }]
        });
        store.UpdateAsync(initial.ProfileRevision, Arg.Any<Action<IOptionsEdit<OptionsMcpClients>>>(),
            Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<Action<IOptionsEdit<OptionsMcpClients>>>()(edit);
            return new OptionsWriteResult(OptionsWriteStatus.Applied);
        });
        var localizer = Substitute.For<IStringLocalizer<AIResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var application = await new StateApplicationFactory(_root, store).CreateAsync(seams => seams.With(service), ct);
        var scope = application.CreateScope(ct);
        var probes = new AIWorkspaceProbeJournal();
        var state = new AgentCapabilityAdministrationState(scope.Resolve<AgentCapabilityFacade>(), scope.Resolve<McpFacade>(), localizer, probes, kind);
        return new Scenario(application, scope, state, service, store, edit, initial, probes);
    }

    private static McpCapabilityEntry External(ExternalMcpClientProfile profile) =>
        new(profile.Name, profile.Description, McpCatalogSourceKind.ExternalClient,
            true, true, true, null, [], externalProfile: profile);

    private sealed record Scenario(MonicaTestApplication Application, MonicaTestScope Scope,
        AgentCapabilityAdministrationState State, IAgentCapabilityService Service, IOptionsEditor<OptionsMcpClients> Store,
        IOptionsEdit<OptionsMcpClients> Edit,
        AgentCapabilityManagementInfo Initial, AIWorkspaceProbeJournal Probes) : IAsyncDisposable
    {
        internal void RecordProbe(AgentCapabilityEntryInfo entry) =>
            Probes.Mcp[(Initial.Revision, entry.Key)] = new(entry.Key, entry.Name, Initial.Revision, null, "Prior evidence");

        public async ValueTask DisposeAsync()
        {
            await State.DisposeAsync();
            await Scope.DisposeAsync();
            await Application.DisposeAsync();
        }
    }

    private sealed class StateApplicationFactory(string root, IOptionsEditor<OptionsMcpClients> editor) : MonicaTestApplicationFactory<AgentCapabilityAdministrationStateTests>
    {
        protected override IEnumerable<System.Reflection.Assembly> TypeDiscoveryAssemblies => [typeof(ModuleMcp).Assembly];

        protected override void ConfigureHost(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder)
            => builder.Services.AddScoped(_ => editor);

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(AIPermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(McpPermissions.Group).AllowAnonymous());
            builder.AddAI(options => options.StorageRootPath = root);
            builder.AddMcp(options => options.EnableProfileEditing = true);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
