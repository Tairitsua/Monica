using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Configuration.Models;
using Monica.AI.Configuration.Services;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Configuration.Abstractions;
using Monica.Core.Configuration;
using Monica.Core.Identity;
using Monica.Core.Results;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp.Facades;

/// <summary>Uses the same editor, reload pipeline and protected settings as a deployed host.</summary>
public sealed class ManagedAISettingsTests
{
    private static readonly ExternalMcpClientProfile Client = new()
    {
        Name = "site", Description = "Local test", Endpoint = "http://127.0.0.1:1/mcp"
    };

    [Fact]
    public async Task Management_WhenConfigurationIsMissing_ShouldAllowReadingCapabilitiesAndProfilesButRejectEdits()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, skills: true, managed: false);
        await using var app = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        var mcp = scope.Resolve<McpFacade>();

        (await capabilities.GetManagementInfoAsync(ct)).Data!.CapabilityRevision.Should().BeNull();
        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Skill, false, ct: ct)).Status.Should().Be(ResultStatus.Forbidden);
        (await mcp.GetManagementInfoAsync(ct)).Data!.ProfileRevision.Should().BeNull();
        (await mcp.SaveExternalProfileAsync(Client, ct: ct)).Status.Should().Be(ResultStatus.Forbidden);
    }

    [Fact]
    public async Task SavingAnUnrelatedSwitch_ShouldKeepTheActiveProviderGeneration()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new McpTestApplicationFactory(files).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var providers = scope.Resolve<AIConfigurationService>();
        var editor = scope.Resolve<IOptionsEditor<OptionsAIProviders>>();
        var initial = providers.CurrentRevision;
        var provider = new AIProviderConfiguration
        {
            ProviderId = "site", Enabled = false,
            Models = [new() { ModelName = "demo", ReasoningLevels = [new() { Id = "high", ProviderValue = "high" }] }]
        };
        (await editor.UpdateAsync(edit => edit.UpsertItem(x => x.Providers, provider), "Add provider", ct))
            .Status.Should().Be(OptionsWriteStatus.Applied);
        var active = providers.CurrentRevision;
        active.Should().BeGreaterThan(initial);
        (await scope.Resolve<AgentCapabilityFacade>().SetEntryEnabledAsync(AgentCapabilityKind.Skill, "example", false, ct: ct))
            .Status.Should().Be(ResultStatus.Ok);
        providers.CurrentRevision.Should().Be(active);

        var changed = provider with { Models = [provider.Models[0] with { ReasoningLevels = [] }] };
        (await editor.UpdateAsync(edit => edit.UpsertItem(x => x.Providers, changed), "Change reasoning levels", ct))
            .Status.Should().Be(OptionsWriteStatus.Applied);
        providers.CurrentRevision.Should().BeGreaterThan(active);
    }

    [Fact]
    public async Task Client_WhenOnlyDescriptionChanges_ShouldRetainProtectedHeadersAndRejectStaleForms()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files);
        const string secret = "synthetic-mcp-header-value";
        await using (var app = await factory.CreateAsync(cancellationToken: ct))
        {
            await using var scope = app.CreateScope(ct);
            var facade = scope.Resolve<McpFacade>();
            var editor = scope.Resolve<IOptionsEditor<OptionsMcpClients>>();
            var runtime = scope.Resolve<ExternalMcpProfileCatalog>();
            var first = (await facade.GetManagementInfoAsync(ct)).Data!.ProfileRevision!;
            first.DefinitionKey.Should().Be("Monica.AI.McpClients");
            using var actor = scope.Resolve<CallerPrincipalScope>().Use(Principal("mcp-manager"));
            var saved = await facade.SaveExternalProfileAsync(Client with
            {
                Headers = new() { ["Authorization"] = secret }
            }, first, ct);
            saved.Status.Should().Be(ResultStatus.Ok, "{0}", saved.Message);
            saved.Data!.Headers.Should().BeEmpty();
            saved.Data.HasStoredHeaders.Should().BeTrue();
            var ciphertext = runtime.Current.Profiles.Single().RequestHeaders!.ProtectedValue;
            ciphertext.Should().NotContain(secret);
            var document = await editor.ReadAsync(ct);
            document.Value.Profiles.Single().RequestHeaders!.ProtectedValue.Should().BeNull();
            var store = scope.Resolve<IConfigurationStore>();
            (await store.GetAsync(first.DefinitionKey, ct))!.LastModifierId.Should().Be("mcp-manager");

            var current = (await facade.GetManagementInfoAsync(ct)).Data!;
            var shown = current.McpEntries.OfType<McpCapabilityEntry>().Single().ExternalProfile!;
            shown.Headers.Should().BeEmpty();
            JsonSerializer.Serialize(current).Should().NotContain(secret).And.NotContain(ciphertext);
            (await facade.SaveExternalProfileAsync(shown with { Endpoint = "http://127.0.0.1:2/mcp" },
                current.ProfileRevision, ct)).Status.Should().Be(ResultStatus.BadRequest);
            (await facade.SaveExternalProfileAsync(shown with { Description = "Renamed" },
                current.ProfileRevision, ct)).Status.Should().Be(ResultStatus.Ok);
            (await facade.DeleteExternalProfileAsync("site", current.ProfileRevision, ct)).Status.Should().Be(ResultStatus.Conflict);
            (await facade.SaveExternalProfileAsync(Client, first, ct)).Status.Should().Be(ResultStatus.Conflict);
            runtime.Current.Profiles.Single().RequestHeaders!.ProtectedValue.Should().Be(ciphertext);
            foreach (var file in Directory.EnumerateFiles(files.Options.Value.StorageRootPath, "*.json", SearchOption.AllDirectories))
                File.ReadAllText(file).Should().NotContain(secret);
        }

        await using var restarted = await factory.CreateAsync(cancellationToken: ct);
        await using var next = restarted.CreateScope(ct);
        var catalog = next.Resolve<ExternalMcpProfileCatalog>();
        var row = catalog.Current.Profiles.Single();
        row.Description.Should().Be("Renamed");
        catalog.Resolve(row).Headers.Should().Contain("Authorization", secret);
        catalog.Resolve(row with { Endpoint = "http://127.0.0.1:2/mcp" }).CannotReadHeaders.Should().BeTrue();
        var cleared = await next.Resolve<McpFacade>().SaveExternalProfileAsync(Client with { ClearStoredHeaders = true }, ct: ct);
        cleared.Status.Should().Be(ResultStatus.Ok);
        catalog.Current.Profiles.Single().RequestHeaders.Should().BeNull();
    }

    [Fact]
    public async Task Capability_WhenEditorsRace_ShouldKeepTheWinnerAndReadIndependentSwitchesAfterRestart()
    {
        using var files = new FileChatStorageFixture();
        var factory = new McpTestApplicationFactory(files);
        var ct = TestContext.Current.CancellationToken;
        await using (var app = await factory.CreateAsync(cancellationToken: ct))
        {
            await using var scope = app.CreateScope(ct);
            var facade = scope.Resolve<AgentCapabilityFacade>();
            var initial = (await facade.GetManagementInfoAsync(ct)).Data!.CapabilityRevision!;
            using var actor = scope.Resolve<CallerPrincipalScope>().Use(Principal("skill-manager"));
            (await facade.SetEntryEnabledAsync(AgentCapabilityKind.Skill, "summary", false, initial, ct))
                .Status.Should().Be(ResultStatus.Ok);
            (await facade.SetEntryEnabledAsync(AgentCapabilityKind.Skill, "summary", true, initial, ct))
                .Status.Should().Be(ResultStatus.Conflict);
            (await facade.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, "lookup", false, ct: ct)).Status.Should().Be(ResultStatus.Ok);
            (await scope.Resolve<IConfigurationStore>().GetAsync(initial.DefinitionKey, ct))!.LastModifierId.Should().Be("skill-manager");
            var state = await scope.Resolve<IAgentCapabilityStateSource>().LoadAsync(ct);
            state.SetEntryEnabled(AgentCapabilityKind.Skill, "summary", true);
            (await scope.Resolve<IAgentCapabilityStateSource>().LoadAsync(ct)).IsEntryEnabled(AgentCapabilityKind.Skill, "summary").Should().BeFalse();
        }
        await using var reopened = await factory.CreateAsync(cancellationToken: ct);
        await using var next = reopened.CreateScope(ct);
        var restored = await next.Resolve<IAgentCapabilityStateSource>().LoadAsync(ct);
        restored.IsEntryEnabled(AgentCapabilityKind.Skill, "SUMMARY").Should().BeFalse();
        restored.IsEntryEnabled(AgentCapabilityKind.Mcp, "Lookup").Should().BeFalse();
        restored.IsEntryEnabled(AgentCapabilityKind.Skill, "unknown").Should().BeTrue();
    }

    private static ClaimsPrincipal Principal(string id) =>
        new(new ClaimsIdentity([new Claim("uid", id), new Claim(ClaimTypes.Name, id)], "test"));
}
