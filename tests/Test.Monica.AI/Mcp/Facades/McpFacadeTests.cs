using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp.Facades;

public sealed class McpFacadeTests
{
    // A write that stopped midway leaves a document that still holds recoverable profile data.
    private const string DAMAGED_STORE_DOCUMENT = """
        {
          "Version": 1,
          "Profiles": [
            {
              "Name": "kept-client",
              "Description": "External client kept-client",
              "Endpoint": "https://kept-client.example/mcp",
              "TransportMode": "AutoDetect",
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteExternalProfileAsync_WhenEntryIsCached_ShouldRemoveItWithoutRequiringAnOverride(
        bool hasRuntimeOverride)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var root = files.Options.Value.StorageRootPath;
        var profilesPath = files.Files.GetPath("external-profiles.json");
        Directory.CreateDirectory(root);
        // A legacy invalid endpoint produces cached discovery metadata through real validation,
        // without opening a network connection. Unavailable profiles must remain deletable.
        var profile = new ExternalMcpClientProfile
        {
            Name = "legacy-client",
            Description = "Persisted external client awaiting endpoint repair",
            Endpoint = "invalid-endpoint"
        };
        await File.WriteAllTextAsync(profilesPath, JsonSerializer.Serialize(new ExternalMcpClientProfileStorePayload
        {
            Profiles = [profile]
        }), Encoding.UTF8, ct);

        var factory = new McpTestApplicationFactory(root, profilesPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var capabilityService = scope.Resolve<IAgentCapabilityService>();
        var stateStore = scope.Resolve<IAgentCapabilityStateStore>();
        var profileStore = scope.Resolve<IExternalMcpClientProfileStore>();
        profileStore.Should().BeOfType<FileExternalMcpClientProfileStore>();

        if (hasRuntimeOverride)
        {
            await capabilityService.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, profile.Name, false, ct);
        }

        var beforeState = await stateStore.LoadAsync(ct);
        beforeState.McpEntries.ContainsKey(profile.Name).Should().Be(hasRuntimeOverride);
        var before = await capabilityService.GetManagementInfoAsync(ct);
        var cachedEntry = before.McpEntries.Should().ContainSingle(entry => entry.Name == profile.Name).Which;
        cachedEntry.IsUserManaged.Should().BeTrue();
        cachedEntry.DiscoveryError.Should().Contain("absolute HTTP or HTTPS URL");

        var deleted = await scope.Resolve<McpFacade>().DeleteExternalProfileAsync(profile.Name, ct);

        deleted.Status.Should().Be(ResultStatus.Ok);
        deleted.Message.Should().BeNull();
        deleted.Data.Should().NotBeNull();
        deleted.Data!.McpEntries.Should().NotContain(entry => entry.Name == profile.Name);
        (await profileStore.LoadAsync(ct)).Should().NotContain(entry => entry.Name == profile.Name);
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

    [Fact]
    public async Task GetManagementInfoAsync_WhenExternalProfileStoreIsUnparseable_ShouldFailNamingTheFileUntilItIsRemoved()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var profilesPath = await WriteDamagedStoreAsync(files);

        // A damaged store does not stop the host from starting.
        var factory = new McpTestApplicationFactory(files.Options.Value.StorageRootPath, profilesPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        var management = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);

        management.Status.Should().Be(ResultStatus.BadRequest);
        management.Data.Should().BeNull();
        management.Message.Should().Contain(profilesPath);

        // Removing the damaged file is the documented recovery; the running host needs no restart.
        File.Delete(profilesPath);

        var recovered = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);

        recovered.Status.Should().Be(ResultStatus.Ok);
        recovered.Message.Should().BeNull();
        recovered.Data.Should().NotBeNull();
        recovered.Data!.McpEntries.Should().NotContain(entry => entry.IsUserManaged);
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenStoreFileIsUnparseable_ShouldFailNamingTheFileAndLeaveItUntouched()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var profilesPath = await WriteDamagedStoreAsync(files);
        var factory = new McpTestApplicationFactory(files.Options.Value.StorageRootPath, profilesPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        var saved = await scope.Resolve<McpFacade>().SaveExternalProfileAsync(new ExternalMcpClientProfile
        {
            Name = "new-client",
            Description = "External client new-client",
            Endpoint = "https://new-client.example/mcp"
        }, ct);

        saved.Status.Should().Be(ResultStatus.BadRequest);
        saved.Data.Should().BeNull();
        saved.Message.Should().Contain(profilesPath);
        (await File.ReadAllTextAsync(profilesPath, ct)).Should().Be(DAMAGED_STORE_DOCUMENT);
    }

    [Fact]
    public async Task DeleteExternalProfileAsync_WhenStoreFileIsUnparseable_ShouldFailNamingTheFileAndLeaveItUntouched()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var profilesPath = await WriteDamagedStoreAsync(files);
        var factory = new McpTestApplicationFactory(files.Options.Value.StorageRootPath, profilesPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        var deleted = await scope.Resolve<McpFacade>().DeleteExternalProfileAsync("kept-client", ct);

        deleted.Status.Should().Be(ResultStatus.BadRequest);
        deleted.Data.Should().BeNull();
        deleted.Message.Should().Contain(profilesPath);
        (await File.ReadAllTextAsync(profilesPath, ct)).Should().Be(DAMAGED_STORE_DOCUMENT);
    }

    [Fact]
    public async Task GetAgentToolsAsync_WhenExternalProfileStoreIsUnparseable_ShouldFailNamingTheFile()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var profilesPath = await WriteDamagedStoreAsync(files);
        var factory = new McpTestApplicationFactory(files.Options.Value.StorageRootPath, profilesPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        // Chat agents receive their tools from this catalog; MCP is enabled in the default capability state.
        Func<Task> getAgentTools = () => scope.Resolve<MonicaMcpCatalog>().GetAgentToolsAsync(new AgentCapabilityState(), ct);

        var failure = (await getAgentTools.Should().ThrowAsync<InvalidDataException>()).Which;
        failure.Message.Should().Contain(profilesPath);
    }

    private static async Task<string> WriteDamagedStoreAsync(FileChatStorageFixture files)
    {
        var path = files.Files.GetPath("external-profiles.json");
        Directory.CreateDirectory(files.Options.Value.StorageRootPath);
        await File.WriteAllTextAsync(path, DAMAGED_STORE_DOCUMENT, TestContext.Current.CancellationToken);
        return path;
    }

    private sealed class McpTestApplicationFactory(string root, string profilesPath)
        : MonicaTestApplicationFactory<McpFacadeTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAI(options => options.StorageRootPath = root);
            builder.AddMcp(options => options.ExternalMcpClientProfileStoreFilePath = profilesPath);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        }
    }
}
