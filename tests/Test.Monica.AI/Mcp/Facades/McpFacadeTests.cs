using AwesomeAssertions;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Results;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp.Facades;

public sealed class McpFacadeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteExternalProfileAsync_WhenEntryIsCached_ShouldRemoveItWithoutRequiringAnOverride(
        bool hasRuntimeOverride)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var profile = new ExternalMcpClientProfile
        {
            Name = "site-client", Description = "Unavailable endpoint", Endpoint = "http://127.0.0.1:1/mcp"
        };
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var capabilityService = scope.Resolve<IAgentCapabilityService>();
        var stateStore = scope.Resolve<IAgentCapabilityStateSource>();
        var profiles = scope.Resolve<ExternalMcpProfileCatalog>();
        (await scope.Resolve<McpFacade>().SaveExternalProfileAsync(profile, ct: ct)).Status.Should().Be(ResultStatus.Ok);

        if (hasRuntimeOverride)
        {
            await capabilityService.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, profile.Name, false, ct: ct);
        }

        var beforeState = await stateStore.LoadAsync(ct);
        beforeState.McpEntries.ContainsKey(profile.Name).Should().Be(hasRuntimeOverride);
        var before = await capabilityService.GetManagementInfoAsync(ct);
        var cachedEntry = before.McpEntries.Should().ContainSingle(entry => entry.Name == profile.Name).Which;
        cachedEntry.IsUserManaged.Should().BeTrue();
        cachedEntry.DiscoveryError.Should().NotBeNullOrWhiteSpace();

        var deleted = await scope.Resolve<McpFacade>().DeleteExternalProfileAsync(profile.Name, before.ProfileRevision, ct);

        deleted.Status.Should().Be(ResultStatus.Ok);
        deleted.Message.Should().BeEmpty();
        profiles.Current.Profiles.Should().NotContain(entry => entry.Name == profile.Name);
        var afterState = await stateStore.LoadAsync(ct);
        afterState.McpEntries.Should().NotContainKey(profile.Name);
        afterState.Revision.Should().Be(beforeState.Revision + (hasRuntimeOverride ? 1 : 0));

        // A fresh scope still uses the host-owned catalog; no explicit refresh repairs the cache.
        await using var subsequentScope = application.CreateScope(ct);
        var subsequent = await subsequentScope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);
        subsequent.Status.Should().Be(ResultStatus.Ok);
        subsequent.Message.Should().BeNull();
        subsequent.Data.Should().NotBeNull();
        subsequent.Data!.McpEntries.Should().NotContain(entry => entry.Name == profile.Name);
        var catalogEntries = await subsequentScope.Resolve<MonicaMcpCatalog>().GetEntriesAsync(afterState, ct);
        catalogEntries.Should().NotContain(entry => entry.Name == profile.Name);
    }
}
