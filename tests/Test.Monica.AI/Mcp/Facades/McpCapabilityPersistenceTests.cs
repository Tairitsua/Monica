using System.Net;
using Monica.AI.Chat.Facades;
using Monica.AI.KnowledgeBase.Facades;
using Monica.AI.RAG.Facades;
using Monica.AI.Configuration.Facades;
using Microsoft.AspNetCore.Routing;
using Monica.Core.Authorization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Monica.AI.Abstractions;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Chat.Models;
using Monica.AI.Facades;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.AI.Models;
using Monica.AI.Services;
using Monica.Core.Results;
using Monica.Modules;
using NSubstitute;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp.Facades;

public sealed class McpCapabilityPersistenceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Catalog_WhenInspectionIsGranted_ShouldKeepExecutionAndExternalHeadersPrivate(bool ai, bool mcp)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        const string secret = "private-connection-header";
        await WriteProfilesAsync(files.Files.GetPath("external-profiles.json"), ct, Valid("private") with
        {
            Endpoint = "invalid-endpoint", Headers = new() { ["Authorization"] = secret }
        });
        var factory = new McpTestApplicationFactory(files, knowledgeBase: true, rag: true, management: auth =>
        {
            if (ai) auth.For(AIPermissions.View, KnowledgeBasePermissions.View, RAGPermissions.View).AllowAnonymous();
            if (mcp) auth.For(McpPermissions.View).AllowAnonymous();
        });
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var inspect = ai ? ResultStatus.Ok : ResultStatus.Unauthorized;
        var management = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);
        management.Status.Should().Be(inspect);
        if (ai) management.Data!.McpEntries.Any(entry => entry.Name == "private").Should().Be(mcp);
        JsonSerializer.Serialize(management.Data).Should().NotContain(secret);
        var profile = scope.Resolve<McpFacade>();
        var catalog = await profile.GetManagementInfoAsync(ct);
        catalog.Status.Should().Be(mcp ? ResultStatus.Ok : ResultStatus.Unauthorized);
        if (mcp) catalog.Data!.McpEntries.Single(entry => entry.Name == "private").McpExternalProfile.Should().BeNull();
        (await profile.SaveExternalProfileAsync(Valid("new"), ct)).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<AIConfigurationFacade>().GetAsync(ct)).Status.Should().Be(inspect);
        (await scope.Resolve<ChatFacade>().CreateSessionAsync(ct: ct)).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<ChatHistoryFacade>().GetCatalogAsync(ct)).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<KnowledgeBaseFacade>().GetAllAsync()).Status.Should().Be(inspect);
        (await scope.Resolve<KnowledgeBaseFacade>().DeleteAsync("missing")).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<RAGIndexingFacade>().GetCollectionReadinessAsync(ct: ct)).Status.Should().Be(inspect);
        (await scope.Resolve<RAGIndexingFacade>().CancelBatchAsync("missing", ct)).Status.Should().Be(ResultStatus.Unauthorized);
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using var response = await http.GetAsync("/ai/providers", ct);
        response.StatusCode.Should().Be(ai ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        var endpoint = application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(route => route.RoutePattern.RawText == "/ai/providers");
        endpoint.Metadata.GetMetadata<OperationalAccessContract>().Should().NotBeNull();
    }

    [Fact]
    public async Task Commands_WhenExternalStoreIsCorrupt_ShouldFailOnlyAtItsOwnBoundaryAndIsolateDisabledChat()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var path = files.Files.GetPath("external-profiles.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{broken", ct);
        var original = await File.ReadAllBytesAsync(path, ct);
        var chatClient = new RecordingChatClient();
        var providerFactory = CreateChatProviderFactory(chatClient);
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(seams => seams.With<IAIProviderFactory>(providerFactory), ct);
        await using var scope = application.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        var mcp = scope.Resolve<McpFacade>();

        var management = await capabilities.GetManagementInfoAsync(ct);
        management.IsFailure().Should().BeTrue();
        management.Data.Should().BeNull();
        management.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        var save = await mcp.SaveExternalProfileAsync(Valid("test"), ct);
        save.IsFailure().Should().BeTrue();
        save.Data.Should().BeNull();
        save.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        var delete = await mcp.DeleteExternalProfileAsync("test", ct);
        delete.IsFailure().Should().BeTrue();
        delete.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        (await File.ReadAllBytesAsync(path, ct)).Should().Equal(original);

        // Independent capability commands commit without querying broken external discovery.
        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Skill, "skill", false, ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetSkillMcpServerEnabledAsync("skill", true, ct)).Status.Should().Be(ResultStatus.Ok);
        var stateStore = scope.Resolve<IAgentCapabilityStateStore>();
        var state = await stateStore.LoadAsync(ct);
        state.IsEntryEnabled(AgentCapabilityKind.Skill, "skill").Should().BeFalse();
        state.IsSkillMcpServerEnabled("skill").Should().BeTrue();

        var chat = scope.Resolve<AIChatService>();
        await using var session = await chat.CreateSessionAsync("provider", ct: ct);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in chat.SendMessageStreamingAsync(session, "First turn", ct)) { }
        });
        failure.Message.Should().Contain(path);
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Failed);
        chatClient.Requests.Should().Be(0);

        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, ct)).Status.Should().Be(ResultStatus.Ok);
        (await stateStore.LoadAsync(ct)).McpEnabled.Should().BeFalse();
        await using var isolated = await chat.CreateSessionAsync("provider", ct: ct);
        await foreach (var _ in chat.SendMessageStreamingAsync(isolated, "Isolated turn", ct)) { }
        isolated.Turns.Single().Status.Should().Be(ChatExecutionStatus.Completed);
        chatClient.Requests.Should().Be(1);
        (await capabilities.GetManagementInfoAsync(ct)).IsFailure().Should().BeTrue();
    }

    [Fact]
    public async Task RefreshAndReload_WhenWarmStoreChanges_ShouldExposeFailureAndRecoverWithoutChangingRevision()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var path = files.Files.GetPath("external-profiles.json");
        await WriteProfilesAsync(path, ct, Valid("original") with { Endpoint = "invalid-endpoint" });
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        var mcp = scope.Resolve<McpFacade>();
        var first = await capabilities.GetManagementInfoAsync(ct);
        first.Status.Should().Be(ResultStatus.Ok);
        var row = first.Data!.McpEntries.Should().ContainSingle().Which;
        row.DiscoveryError.Should().Contain("absolute HTTP or HTTPS URL");
        row.Tools.Should().BeEmpty();
        row.IsUserManaged.Should().BeTrue();
        File.Exists(files.Files.GetPath("capabilities.json")).Should().BeFalse();

        await File.WriteAllTextAsync(path, "{broken", ct);
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().ContainSingle(entry => entry.Name == "original");
        (await capabilities.RefreshAsync(ct)).Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        (await capabilities.GetManagementInfoAsync(ct)).IsFailure().Should().BeTrue();
        (await mcp.ReloadExternalProfilesAsync(ct)).Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);

        // The failed cold load is not cached. All structurally valid rows remain individually repairable.
        await WriteProfilesAsync(path, ct,
            Valid("description") with { Description = " " },
            Valid("timeout") with { ConnectionTimeoutSeconds = 0 },
            Valid("endpoint") with { Endpoint = "invalid-endpoint" });
        var recovered = await capabilities.GetManagementInfoAsync(ct);
        recovered.Status.Should().Be(ResultStatus.Ok, recovered.Message);
        recovered.Data!.McpEntries.Should().HaveCount(3).And.OnlyContain(entry =>
            entry.DiscoveryError != null && entry.Tools.Count == 0 && entry.IsUserManaged);
        recovered.Data.McpEntries.Single(entry => entry.Name == "timeout").McpExternalProfile!.ConnectionTimeoutSeconds.Should().Be(0);
        recovered.Data.Revision.Should().Be(first.Data.Revision);

        await WriteProfilesAsync(path, ct, Valid("reloaded") with { Endpoint = "invalid-endpoint" });
        (await mcp.ReloadExternalProfilesAsync(ct)).Status.Should().Be(ResultStatus.Ok);
        var reloaded = await capabilities.GetManagementInfoAsync(ct);
        reloaded.Data!.McpEntries.Should().ContainSingle(entry => entry.Name == "reloaded");
        reloaded.Data.Revision.Should().Be(first.Data.Revision);
        File.Exists(files.Files.GetPath("capabilities.json")).Should().BeFalse();
        File.Exists(files.Files.GetPath("capabilities.json.lock")).Should().BeFalse();
    }

    [Fact]
    public async Task SaveExternalProfileAsync_WhenReadBoundaryIsUnavailable_ShouldReturnNormalizedCommittedRowOnly()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var unavailable = Substitute.For<IAgentCapabilityService>();
        unavailable.GetManagementInfoAsync(Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<AgentCapabilityManagementInfo>(new InvalidDataException("Unavailable capability source.")));
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(seams => seams.With<IAgentCapabilityService>(unavailable), ct);
        await using var scope = application.CreateScope(ct);

        var result = await scope.Resolve<McpFacade>().SaveExternalProfileAsync(Valid(" new-client ") with
        {
            Description = " New description ",
            Headers = new() { [" X-Key "] = " value " }
        }, ct);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data!.Name.Should().Be("new-client");
        result.Data.Description.Should().Be("New description");
        result.Data.Headers.Should().Contain("X-Key", "value");
        var saved = (await scope.Resolve<IExternalMcpClientProfileStore>().LoadAsync(ct)).Should().ContainSingle().Which;
        saved.Name.Should().Be(result.Data.Name);
        saved.Headers.Should().BeEquivalentTo(result.Data.Headers);
        File.Exists(files.Files.GetPath("capabilities.json")).Should().BeFalse();
        await unavailable.DidNotReceive().GetManagementInfoAsync(Arg.Any<CancellationToken>());
        await unavailable.DidNotReceive().RefreshAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("local")]
    [InlineData("code")]
    [InlineData("knowledge-base-lookup")]
    public async Task SaveExternalProfileAsync_WhenNameIsProtected_ShouldRejectWithoutReadingStoresOrDiscovery(string name)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var store = Substitute.For<IExternalMcpClientProfileStore>();
        var factory = new McpTestApplicationFactory(files, [new DisabledMcpServer()], knowledgeBase: true,
            configureMcp: registration => registration.AddMcpClient("code", "Code profile", "https://example.invalid/mcp"));
        await using var application = await factory.CreateAsync(seams => seams.With(store), ct);
        await using var scope = application.CreateScope(ct);

        var result = await scope.Resolve<McpFacade>().SaveExternalProfileAsync(Valid($" {name.ToUpperInvariant()} "), ct);

        result.IsFailure().Should().BeTrue();
        result.Data.Should().BeNull();
        result.Message.Should().Contain("cannot be overwritten");
        await store.DidNotReceive().LoadAsync(Arg.Any<CancellationToken>());
        await store.DidNotReceive().SaveAsync(Arg.Any<ExternalMcpClientProfile>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(" LOCAL ")]
    [InlineData(" CODE ")]
    [InlineData(" knowledge-base-lookup ")]
    public async Task GetManagementInfoAsync_WhenPersistedNameConflictsWithProtectedEntry_ShouldRejectColdLoad(string name)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var path = files.Files.GetPath("external-profiles.json");
        await WriteProfilesAsync(path, ct, Valid(name));
        var factory = new McpTestApplicationFactory(files, [new DisabledMcpServer()], knowledgeBase: true,
            configureMcp: registration => registration.AddMcpClient("code", "Code profile", "https://example.invalid/mcp"));
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        var result = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);
        result.IsFailure().Should().BeTrue();
        result.Data.Should().BeNull();
        result.Message.Should().Be("AgentCapability operation failed.");
    }

    [Fact]
    public async Task CapabilityToggles_WhenExternalClientIsHealthy_ShouldReuseTheConnectedToolUntilExplicitReload()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        // Production discovery connects to a scenario-owned MCP peer on an ephemeral loopback port.
        var peerBuilder = WebApplication.CreateSlimBuilder();
        peerBuilder.Logging.ClearProviders();
        peerBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        peerBuilder.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = true).WithTools<LoopbackTools>();
        await using var peer = peerBuilder.Build();
        peer.MapMcp("/mcp");
        await peer.StartAsync(ct);

        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        var mcp = scope.Resolve<McpFacade>();
        var catalog = scope.Resolve<MonicaMcpCatalog>();
        var stateStore = scope.Resolve<IAgentCapabilityStateStore>();
        (await mcp.SaveExternalProfileAsync(Valid("peer") with
        {
            Endpoint = peer.Urls.Single() + "/mcp",
            TransportMode = HttpTransportMode.StreamableHttp
        }, ct)).Status.Should().Be(ResultStatus.Ok);
        var tool = (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().ContainSingle().Which;
        tool.Name.Should().Be("ping");

        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, "peer", false, ct)).Status.Should().Be(ResultStatus.Ok);
        (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().BeEmpty();
        (await capabilities.SetSkillMcpServerEnabledAsync("skill", true, ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, "peer", true, ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, true, ct)).Status.Should().Be(ResultStatus.Ok);
        (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().ContainSingle().Which.Should().BeSameAs(tool);
        var revision = (await stateStore.LoadAsync(ct)).Revision;

        (await capabilities.RefreshAsync(ct)).Data!.Revision.Should().Be(revision);
        (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().ContainSingle().Which.Should().NotBeSameAs(tool);
    }

    [Fact]
    public async Task DeleteExternalProfileAsync_WhenOverrideCleanupFails_ShouldReportCommittedDeletion()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await WriteProfilesAsync(files.Files.GetPath("external-profiles.json"), ct,
            Valid("profile") with { Endpoint = "invalid-endpoint" });
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().ContainSingle();
        var statePath = files.Files.GetPath("capabilities.json");
        await File.WriteAllTextAsync(statePath, "{broken", ct);

        var deleted = await scope.Resolve<McpFacade>().DeleteExternalProfileAsync("profile", ct);

        deleted.Status.Should().Be(ResultStatus.Ok);
        deleted.Message.Should().Contain("was deleted").And.Contain("override");
        (await scope.Resolve<IExternalMcpClientProfileStore>().LoadAsync(ct)).Should().BeEmpty();
        (await File.ReadAllTextAsync(statePath, ct)).Should().Be("{broken");
        await File.WriteAllTextAsync(statePath, "{}", ct);
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAndDeleteExternalProfileAsync_WhenCallerCancelsAfterCommit_ShouldStillInvalidateCache()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var path = files.Files.GetPath("external-profiles.json");
        var disk = new FileExternalMcpClientProfileStore(Options.Create(new ModuleMcpOption
        {
            ExternalMcpClientProfileStoreFilePath = path
        }), NullLogger<FileExternalMcpClientProfileStore>.Instance);
        await WriteProfilesAsync(path, ct, Valid("original") with { Endpoint = "invalid-endpoint" });
        using var cancellation = new CancellationTokenSource();
        var store = new CancelAfterCommitStore(disk, cancellation);
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(seams => seams.With<IExternalMcpClientProfileStore>(store), ct);
        await using var scope = application.CreateScope(ct);
        var mcp = scope.Resolve<McpFacade>();
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().ContainSingle();

        var saved = await mcp.SaveExternalProfileAsync(Valid("new"), cancellation.Token);
        saved.Status.Should().Be(ResultStatus.Ok);
        cancellation.IsCancellationRequested.Should().BeTrue();
        // Avoid contacting an external endpoint: substitute a structurally valid invalid row on disk.
        // A cold read after the write must see this manual edit, not the original cached snapshot.
        await WriteProfilesAsync(path, ct, Valid("new") with { Endpoint = "invalid-endpoint" });
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().ContainSingle(entry => entry.Name == "new");

        using var deletionCancellation = new CancellationTokenSource();
        store.Cancellation = deletionCancellation;
        var deleted = await mcp.DeleteExternalProfileAsync("new", deletionCancellation.Token);
        deleted.Status.Should().Be(ResultStatus.Ok);
        deleted.Message.Should().Contain("was deleted");
        (await capabilities.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().BeEmpty();
    }

    private static ExternalMcpClientProfile Valid(string name) => new()
    {
        Name = name,
        Description = "Test profile",
        Endpoint = "https://example.invalid/mcp"
    };

    private static Task WriteProfilesAsync(string path, CancellationToken ct, params ExternalMcpClientProfile[] profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.WriteAllTextAsync(path,
            JsonSerializer.Serialize(new ExternalMcpClientProfileStorePayload { Profiles = [.. profiles] }), ct);
    }

    private static IAIProviderFactory CreateChatProviderFactory(RecordingChatClient client)
    {
        var provider = Substitute.For<IAIProvider>();
        provider.Info.Returns(new AIProviderInfo
        {
            ProviderId = "provider", DisplayName = "Test", ProviderType = "Test", DefaultModel = "model",
            SupportedModels = [new LLMModelInfo { ModelName = "model", ContextWindow = 100000, MaxOutputTokens = 8192 }]
        });
        provider.GetChatClient(Arg.Any<string?>()).Returns(client);
        var lease = Substitute.For<IAIProviderLease>();
        lease.Provider.Returns(provider);
        lease.RedactDiagnostic(Arg.Any<string>()).Returns(call => call.Arg<string>());
        var factory = Substitute.For<IAIProviderFactory>();
        factory.GetProviderInfo("provider").Returns(_ => provider.Info);
        factory.AcquireProvider(Arg.Any<string?>()).Returns(lease);
        return factory;
    }

    private sealed class RecordingChatClient : IChatClient
    {
        internal int Requests { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests++;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "answer");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(IChatClient) ? this : null;
        public void Dispose() { }
    }

    private sealed class CancelAfterCommitStore(IExternalMcpClientProfileStore inner, CancellationTokenSource cancellation)
        : IExternalMcpClientProfileStore
    {
        internal CancellationTokenSource Cancellation { get; set; } = cancellation;
        public Task<IReadOnlyList<ExternalMcpClientProfile>> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);

        public async Task SaveAsync(ExternalMcpClientProfile profile, CancellationToken ct = default)
        {
            await inner.SaveAsync(profile, ct);
            Cancellation.Cancel();
        }

        public async Task<bool> DeleteAsync(string name, CancellationToken ct = default)
        {
            var deleted = await inner.DeleteAsync(name, ct);
            Cancellation.Cancel();
            return deleted;
        }
    }

    private sealed class DisabledMcpServer : global::Monica.AI.Mcp.Abstractions.McpServer<DisabledMcpServer>
    {
        public override McpServerDefinition Definition { get; } = new("local", "Protected local definition");
        public override bool IsEnabled => false;
    }

    public sealed class LoopbackTools
    {
        [McpServerTool(Name = "ping")]
        public static string Ping() => "pong";
    }
}
