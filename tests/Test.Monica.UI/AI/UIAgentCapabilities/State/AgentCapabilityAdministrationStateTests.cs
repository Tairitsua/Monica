using Xunit;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Shared.Support;
using Monica.AI.UI.UIAgentCapabilities.State;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using NSubstitute;

namespace Test.Monica.AI.UI.UIAgentCapabilities.State;

public sealed class AgentCapabilityAdministrationStateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("monica-capability-ui-").FullName;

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
        state.Management.Should().BeSameAs(refreshed);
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
        var capturedAt = state.CapturedAt;
        scenario.RecordProbe(scenario.Initial.McpEntries[0]);
        scenario.Service.RefreshAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            Task.FromException<AgentCapabilityManagementInfo>(new InvalidDataException("Discovery failed: header-secret")));

        (await state.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeFalse();

        state.Management.Should().BeSameAs(scenario.Initial);
        state.CapturedAt.Should().Be(capturedAt);
        state.IsStale.Should().BeTrue();
        state.Error.Should().NotBeNullOrWhiteSpace().And.NotContain("header-secret");
        scenario.Probes.Mcp.Should().BeEmpty();
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("entry")]
    [InlineData("exposure")]
    [InlineData("save")]
    [InlineData("delete")]
    public async Task Mutation_WhenPersistedButReadbackFails_ShouldReturnWarningAndRetainStaleSnapshot(string command)
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var capturedAt = state.CapturedAt;
        var entry = scenario.Initial.McpEntries[0];
        var skill = scenario.Initial.Skills[0];
        var affected = command == "exposure" ? scenario.Initial.McpEntries[1] : entry;
        scenario.RecordProbe(affected);
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            Task.FromException<AgentCapabilityManagementInfo>(new InvalidDataException("Readback failed: header-secret")));

        var outcome = command switch
        {
            "catalog" => await state.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false),
            "entry" => await state.SetEntryEnabledAsync(entry, false),
            "exposure" => await state.SetSkillMcpServerEnabledAsync(skill, true),
            "save" => await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry),
                entry.McpExternalProfile! with { Description = "Updated" }, TestContext.Current.CancellationToken),
            "delete" => await state.DeleteExternalProfileAsync(entry),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedButRefreshFailed);
        outcome.Persisted.Should().BeTrue();
        outcome.Error.Should().BeNull();
        outcome.Warning.Should().Be("Capabilities:Administration:SavedRefreshFailed");
        state.Management.Should().BeSameAs(scenario.Initial);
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
                await scenario.Service.Received(1).SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, Arg.Any<CancellationToken>());
                break;
            case "entry":
                await scenario.Service.Received(1).SetEntryEnabledAsync(AgentCapabilityKind.Mcp, entry.Name, false, Arg.Any<CancellationToken>());
                break;
            case "exposure":
                await scenario.Service.Received(1).SetSkillMcpServerEnabledAsync(skill.Name, true, Arg.Any<CancellationToken>());
                break;
            case "save":
                await scenario.Store.Received(1).SaveAsync(Arg.Is<ExternalMcpClientProfile>(profile =>
                    profile.Description == "Updated"), Arg.Any<CancellationToken>());
                break;
            case "delete":
                await scenario.Store.Received(1).DeleteAsync(entry.Name, Arg.Any<CancellationToken>());
                await scenario.Service.Received(1).RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, entry.Name, Arg.Any<CancellationToken>());
                break;
        }

        var recovered = scenario.Initial with { Revision = scenario.Initial.Revision + 1 };
        scenario.Service.RefreshAsync(Arg.Any<CancellationToken>()).Returns(recovered);
        (await state.ReloadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        state.Management.Should().BeSameAs(recovered);
        state.IsStale.Should().BeFalse();
        state.Error.Should().BeNull();
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenWriteFails_ShouldReturnWriteErrorWithoutReadbackOrProbeEviction()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var entry = scenario.Initial.McpEntries[0];
        var draft = entry.McpExternalProfile! with { Description = "Updated" };
        scenario.RecordProbe(entry);
        scenario.Store.SaveAsync(Arg.Any<ExternalMcpClientProfile>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new InvalidDataException("Store failed: header-secret")));

        var outcome = await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry), draft, TestContext.Current.CancellationToken);

        outcome.Persisted.Should().BeFalse();
        outcome.Status.Should().Be(CapabilityMutationStatus.WriteFailed);
        outcome.Error.Should().NotBeNullOrWhiteSpace().And.NotContain("header-secret");
        outcome.Warning.Should().BeNull();
        state.Management.Should().BeSameAs(scenario.Initial);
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
        var entry = scenario.Initial.McpEntries[0];
        var sibling = scenario.Initial.McpEntries[1];
        scenario.RecordProbe(entry);
        scenario.RecordProbe(sibling);
        var capturedAt = state.CapturedAt;
        var draft = entry.McpExternalProfile! with { Description = "Updated" };
        var updated = scenario.Initial with { McpEntries = [External(draft), sibling] };
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(updated);

        var outcome = await state.SaveExternalProfileAsync(state.CaptureExternalProfile(entry), draft, TestContext.Current.CancellationToken);

        outcome.Status.Should().Be(CapabilityMutationStatus.Saved);
        outcome.Error.Should().BeNull();
        outcome.Warning.Should().BeNull();
        state.Management.Should().BeSameAs(updated);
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
        var entry = scenario.Initial.McpEntries[0];
        scenario.RecordProbe(entry);
        using var cancellation = new CancellationTokenSource();
        scenario.Store.SaveAsync(Arg.Any<ExternalMcpClientProfile>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            });

        var outcome = await state.SaveExternalProfileAsync(entry.McpExternalProfile! with { Description = "Updated" }, cancellation.Token);

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedButRefreshFailed);
        outcome.Persisted.Should().BeTrue();
        state.IsStale.Should().BeTrue();
        state.Probe(entry.Key).Should().BeNull();
    }

    [Fact]
    public async Task DeleteExternalProfileAsync_WhenOverrideCleanupFailsButReadbackSucceeds_ShouldReportWarning()
    {
        await using var scenario = await CreateScenarioAsync();
        var state = scenario.State;
        (await state.LoadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        var entry = scenario.Initial.McpEntries[0];
        scenario.RecordProbe(entry);
        scenario.Service.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, entry.Name, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new IOException("Override store unavailable.")));
        var after = scenario.Initial with { McpEntries = [scenario.Initial.McpEntries[1]] };
        scenario.Service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(after);

        var outcome = await state.DeleteExternalProfileAsync(entry);

        outcome.Status.Should().Be(CapabilityMutationStatus.PersistedButOverrideCleanupFailed);
        outcome.Warning.Should().Be("Capabilities:Administration:DeletedOverrideCleanupFailed");
        outcome.Error.Should().BeNull();
        state.Management.Should().BeSameAs(after);
        state.IsStale.Should().BeFalse();
        state.Probe(entry.Key).Should().BeNull();
    }

    private async Task<Scenario> CreateScenarioAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = new ExternalMcpClientProfile
        {
            Name = "external", Description = "External example", Endpoint = "https://example.invalid/mcp",
            Headers = new() { ["X-Key"] = "header-secret" }
        };
        var skill = new AgentCapabilityEntryInfo(AgentCapabilityKind.Skill, "skill", "Skill", "Skill example",
            null, null, [], true, true, true, null, [], [], skillMcpServerName: "skill-server", canExposeAsMcpServer: true);
        var skillMcp = new AgentCapabilityEntryInfo(AgentCapabilityKind.Mcp, "skill-server", "Skill server", "Skill-backed test server",
            null, null, [], true, true, true, null, [], [], mcpSourceKind: McpCatalogSourceKind.SkillServer);
        var initial = new AgentCapabilityManagementInfo(true, true, 4, [skill], [External(profile), skillMcp], []);
        var service = Substitute.For<IAgentCapabilityService>();
        service.GetManagementInfoAsync(Arg.Any<CancellationToken>()).Returns(initial);
        var store = Substitute.For<IExternalMcpClientProfileStore>();
        store.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        var localizer = Substitute.For<IStringLocalizer<AIResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        var application = await new StateApplicationFactory(_root).CreateAsync(seams => seams.With(service).With(store), ct);
        var scope = application.CreateScope(ct);
        var probes = new AIWorkspaceProbeJournal();
        var state = new AgentCapabilityAdministrationState(scope.Resolve<AgentCapabilityFacade>(), scope.Resolve<McpFacade>(), localizer, probes, AgentCapabilityKind.Skill);
        return new Scenario(application, scope, state, service, store, initial, probes);
    }

    private static AgentCapabilityEntryInfo External(ExternalMcpClientProfile profile) =>
        new(AgentCapabilityKind.Mcp, profile.Name, profile.Name, profile.Description, null, null, [],
            true, true, true, null, [], [], mcpSourceKind: McpCatalogSourceKind.ExternalClient,
            mcpExternalProfile: profile, isUserManaged: true);

    private sealed record Scenario(MonicaTestApplication Application, MonicaTestScope Scope,
        AgentCapabilityAdministrationState State, IAgentCapabilityService Service, IExternalMcpClientProfileStore Store,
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

    private sealed class StateApplicationFactory(string root) : MonicaTestApplicationFactory<AgentCapabilityAdministrationStateTests>
    {
        protected override IEnumerable<System.Reflection.Assembly> TypeDiscoveryAssemblies => [typeof(ModuleMcp).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(AIPermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(McpPermissions.Group).AllowAnonymous());
            builder.AddAI(options => options.StorageRootPath = root);
            builder.AddMcp(options => options.ExternalMcpClientProfileStoreFilePath = Path.Combine(root, "profiles.json"));
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
