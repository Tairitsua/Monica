using Monica.Core.Configuration;
using System.Net;
using Monica.AI.Chat.Facades;
using Monica.AI.Configuration.Facades;
using Microsoft.AspNetCore.Routing;
using Monica.Core.Authorization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Monica.AI.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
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
        var factory = new McpTestApplicationFactory(files, skills: true,
            configureHost: builder => builder.Services.Configure<OptionsMcpClients>(options =>
                options.Profiles.Add(new McpClientSettings
                {
                    Name = "private", Description = "Restricted connection", Endpoint = "http://127.0.0.1:1",
                    RequestHeaders = new McpRequestHeaders { ProtectedValue = secret }
                })), management: auth =>
        {
            if (ai) auth.For(AIPermissions.View).AllowAnonymous();
            if (mcp) auth.For(McpPermissions.View).AllowAnonymous();
        });
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var inspect = ai ? ResultStatus.Ok : ResultStatus.Unauthorized;
        var management = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);
        management.Status.Should().Be(inspect);
        (await scope.Resolve<AgentCapabilityFacade>().GetReferenceCandidatesAsync(ct)).Status.Should().Be(ResultStatus.Unauthorized);
        if (ai) management.Data!.McpEntries.Any(entry => entry.Name == "private").Should().Be(mcp);
        JsonSerializer.Serialize(management.Data).Should().NotContain(secret);
        var profile = scope.Resolve<McpFacade>();
        var catalog = await profile.GetManagementInfoAsync(ct);
        catalog.Status.Should().Be(mcp ? ResultStatus.Ok : ResultStatus.Unauthorized);
        if (mcp)
        {
            var client = catalog.Data!.McpEntries.OfType<McpCapabilityEntry>().Single(entry => entry.Name == "private");
            client.Origin.Should().Be(McpCatalogSourceKind.ExternalClient);
            client.ExternalProfile.Should().BeNull();
            client.DisplayUrl.Should().BeNull();
            client.EndpointPath.Should().BeNull();
        }
        (await profile.SaveExternalProfileAsync(Valid("new"), ct: ct)).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<AIConfigurationFacade>().GetAsync(ct)).Status.Should().Be(inspect);
        (await scope.Resolve<ChatFacade>().CreateSessionAsync(ct: ct)).Status.Should().Be(ResultStatus.Unauthorized);
        (await scope.Resolve<ChatHistoryFacade>().GetCatalogAsync(ct)).Status.Should().Be(ResultStatus.Unauthorized);
        using var http = McpTestApplicationFactory.CreateHttpClient(application);
        using var response = await http.GetAsync("/ai/providers", ct);
        response.StatusCode.Should().Be(ai ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        var endpoint = application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(route => route.RoutePattern.RawText == "/ai/providers");
        endpoint.Metadata.GetMetadata<OperationalAccessContract>().Should().NotBeNull();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ChatReferences_ShouldOnlyIncludeEnabledEntriesFromVisibleCatalogs(bool skills, bool mcp)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files,
            [new TestMcpServer("assistant", localTools: true), new TestMcpServer("host-only")],
            skills: true, aiEndpoints: false, management: auth =>
            {
                auth.For(AIPermissions.Chat).AllowAnonymous();
                if (skills) auth.For(AIPermissions.View).AllowAnonymous();
                if (mcp) auth.For(McpPermissions.View).AllowAnonymous();
            });
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);

        var candidates = await scope.Resolve<AgentCapabilityFacade>().GetReferenceCandidatesAsync(ct);

        candidates.Status.Should().Be(ResultStatus.Ok);
        var expected = new List<(AgentCapabilityKind Kind, string Name)>();
        if (skills) expected.Add((AgentCapabilityKind.Skill, ProviderCountSkill.NAME));
        if (mcp) expected.Add((AgentCapabilityKind.Mcp, "assistant"));
        candidates.Data!.Select(entry => (entry.Kind, entry.Name)).Should().Equal(expected);
    }

    [Fact]
    public async Task Commands_WhenExternalStoreIsCorrupt_ShouldFailOnlyAtItsOwnBoundaryAndIsolateDisabledChat()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        const string path = "invalid managed clients";
        var unavailable = Substitute.For<IOptionsEditor<OptionsMcpClients>>();
        unavailable.ReadAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<OptionsDocument<OptionsMcpClients>>(
            new InvalidDataException(path)));
        unavailable.UpdateAsync(Arg.Any<Action<IOptionsEdit<OptionsMcpClients>>>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OptionsWriteResult>(new InvalidDataException(path)));
        var chatClient = new RecordingChatClient();
        var providerFactory = CreateChatProviderFactory(chatClient);
        var monitor = Substitute.For<IOptionsMonitor<OptionsMcpClients>>();
        monitor.CurrentValue.Returns(_ => throw new InvalidDataException(path));
        var factory = new McpTestApplicationFactory(files, configureHost: builder =>
            builder.Services.AddSingleton(monitor));
        await using var application = await factory.CreateAsync(seams =>
            seams.With<IAIProviderFactory>(providerFactory).With(unavailable), ct);
        await using var scope = application.CreateScope(ct);
        var capabilities = scope.Resolve<AgentCapabilityFacade>();
        var mcp = scope.Resolve<McpFacade>();

        var management = await capabilities.GetManagementInfoAsync(ct);
        management.IsFailure().Should().BeTrue();
        management.Data.Should().BeNull();
        management.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        var save = await mcp.SaveExternalProfileAsync(Valid("test"), ct: ct);
        save.IsFailure().Should().BeTrue();
        save.Data.Should().BeNull();
        save.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);
        var delete = await mcp.DeleteExternalProfileAsync("test", ct: ct);
        delete.IsFailure().Should().BeTrue();
        delete.Message.Should().NotBeNullOrWhiteSpace().And.NotContain(path);

        // Independent capability commands commit without querying broken external discovery.
        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Skill, "skill", false, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        var stateStore = scope.Resolve<IAgentCapabilityStateSource>();
        var state = await stateStore.LoadAsync(ct);
        state.IsEntryEnabled(AgentCapabilityKind.Skill, "skill").Should().BeFalse();

        var chat = scope.Resolve<AIChatService>();
        await using var session = await chat.CreateSessionAsync("provider", ct: ct);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in chat.SendMessageStreamingAsync(session, "First turn", ct)) { }
        });
        failure.Message.Should().Contain(path);
        session.Turns.Single().Status.Should().Be(ChatExecutionStatus.Failed);
        chatClient.Requests.Should().Be(0);

        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        (await stateStore.LoadAsync(ct)).McpEnabled.Should().BeFalse();
        await using var isolated = await chat.CreateSessionAsync("provider", ct: ct);
        await foreach (var _ in chat.SendMessageStreamingAsync(isolated, "Isolated turn", ct)) { }
        isolated.Turns.Single().Status.Should().Be(ChatExecutionStatus.Completed);
        chatClient.Requests.Should().Be(1);
        (await capabilities.GetManagementInfoAsync(ct)).IsFailure().Should().BeTrue();
    }

    [Fact]
    public async Task Management_WhenAnotherScopeCommits_ShouldRefreshTheWarmCacheWithoutChangingSwitches()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await using var scope = application.CreateScope(ct);
        var mcp = scope.Resolve<McpFacade>();
        var original = (await mcp.GetManagementInfoAsync(ct)).Data!;
        original.McpEntries.Should().BeEmpty();

        await using var other = application.CreateScope(ct);
        var result = await other.Resolve<IOptionsEditor<OptionsMcpClients>>().UpdateAsync(original.ProfileRevision!,
            edit => edit.UpsertItem(x => x.Profiles, new McpClientSettings
            {
                Name = "other", Description = "Managed", Endpoint = "http://127.0.0.1:1"
            }), "Edit through configuration", ct);

        result.IsSuccess.Should().BeTrue("{0}", result.Message);
        var current = (await mcp.GetManagementInfoAsync(ct)).Data!;
        current.McpEntries.Should().ContainSingle().Which.Name.Should().Be("other");
        current.ProfileRevision.Should().NotBe(original.ProfileRevision);
        current.CapabilityRevision.Should().Be(original.CapabilityRevision);
        (await mcp.ReloadExternalProfilesAsync(ct)).IsSuccess().Should().BeTrue();
        (await mcp.RefreshAsync(ct)).Data!.McpEntries.Should().ContainSingle();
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
        }, ct: ct);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data!.Name.Should().Be("new-client");
        result.Data.Description.Should().Be("New description");
        result.Data.Headers.Should().BeEmpty();
        result.Data.HasStoredHeaders.Should().BeTrue();
        var profiles = scope.Resolve<ExternalMcpProfileCatalog>();
        var saved = profiles.Current.Profiles.Should().ContainSingle().Which;
        saved.Name.Should().Be(result.Data.Name);
        profiles.Resolve(saved).Headers.Should().Contain("X-Key", "value");
        // Existing deployments protect headers with this purpose across assembly renames.
        var protector = scope.Resolve<IDataProtectionProvider>()
            .CreateProtector("Monica.Mcp.RequestHeaders.v1", "NEW-CLIENT", saved.Endpoint);
        var headers = protector.Unprotect(saved.RequestHeaders!.ProtectedValue!);
        JsonSerializer.Deserialize<Dictionary<string, string>>(headers).Should().Contain("X-Key", "value");
        File.Exists(files.Files.GetPath("capabilities.json")).Should().BeFalse();
        await unavailable.DidNotReceive().GetManagementInfoAsync(Arg.Any<CancellationToken>());
        await unavailable.DidNotReceive().RefreshAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("local")]
    [InlineData("code")]
    [InlineData(ProviderCountSkill.NAME)]
    public async Task SaveExternalProfileAsync_WhenNameIsProtected_ShouldRejectWithoutReadingStoresOrDiscovery(string name)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var store = Substitute.For<IOptionsEditor<OptionsMcpClients>>();
        var factory = new McpTestApplicationFactory(files, [new DisabledMcpServer()], skills: true,
            configureMcp: registration => registration.Publish(ProviderCountSkill.NAME, tools => tools.IncludeSkill<ProviderCountSkill>())
                .AddMcpClient("code", "Code profile", "https://example.invalid/mcp"));
        await using var application = await factory.CreateAsync(seams => seams.With(store), ct);
        await using var scope = application.CreateScope(ct);

        var result = await scope.Resolve<McpFacade>().SaveExternalProfileAsync(Valid($" {name.ToUpperInvariant()} "), ct: ct);

        result.IsFailure().Should().BeTrue();
        result.Data.Should().BeNull();
        result.Message.Should().Contain("cannot be overwritten");
        store.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData(" LOCAL ")]
    [InlineData(" CODE ")]
    [InlineData(" " + ProviderCountSkill.NAME + " ")]
    public async Task GetManagementInfoAsync_WhenPersistedNameConflictsWithProtectedEntry_ShouldRejectColdLoad(string name)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new McpTestApplicationFactory(files, [new DisabledMcpServer()], skills: true,
            configureHost: builder => builder.Services.Configure<OptionsMcpClients>(settings =>
                settings.Profiles.Add(new McpClientSettings
                {
                    Name = name, Description = "Conflicting", Endpoint = "http://127.0.0.1:1"
                })),
            configureMcp: registration => registration.Publish(ProviderCountSkill.NAME, tools => tools.IncludeSkill<ProviderCountSkill>())
                .AddMcpClient("code", "Code profile", "https://example.invalid/mcp"));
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
        var stateStore = scope.Resolve<IAgentCapabilityStateSource>();
        (await mcp.SaveExternalProfileAsync(Valid("peer") with
        {
            Endpoint = peer.Urls.Single() + "/mcp",
            TransportMode = HttpTransportMode.StreamableHttp
        }, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        var tool = (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().ContainSingle().Which;
        tool.Name.Should().Be("ping");

        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, "peer", false, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        (await catalog.GetAgentToolsAsync(await stateStore.LoadAsync(ct), ct)).Should().BeEmpty();
        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, false, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetEntryEnabledAsync(AgentCapabilityKind.Mcp, "peer", true, ct: ct)).Status.Should().Be(ResultStatus.Ok);
        (await capabilities.SetCatalogEnabledAsync(AgentCapabilityKind.Mcp, true, ct: ct)).Status.Should().Be(ResultStatus.Ok);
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
        var capabilities = Substitute.For<IAgentCapabilityService>();
        capabilities.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, "profile", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OptionsWriteResult>(new InvalidOperationException("Unavailable")));
        await using var application = await new McpTestApplicationFactory(files).CreateAsync(seams => seams.With(capabilities), ct);
        await using var scope = application.CreateScope(ct);
        var mcp = scope.Resolve<McpFacade>();
        (await mcp.SaveExternalProfileAsync(Valid("profile"), ct: ct)).IsSuccess().Should().BeTrue();
        var deleted = await mcp.DeleteExternalProfileAsync("profile", ct: ct);

        deleted.Status.Should().Be(ResultStatus.Ok);
        deleted.Message.Should().Contain("was deleted").And.Contain("override");
        scope.Resolve<ExternalMcpProfileCatalog>().Current.Profiles.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveAndDeleteExternalProfileAsync_WhenCallerCancelsAfterCommit_ShouldStillInvalidateCache()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var app = await new McpTestApplicationFactory(files).CreateAsync(cancellationToken: ct);
        await using var scope = app.CreateScope(ct);
        var mcp = scope.Resolve<McpFacade>();
        var monitor = scope.Resolve<IOptionsMonitor<OptionsMcpClients>>();
        var initial = (await mcp.GetManagementInfoAsync(ct)).Data!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using (monitor.OnChange(_ => cancellation.Cancel()))
        {
            var saved = await mcp.SaveExternalProfileAsync(Valid("new"), initial.ProfileRevision, cancellation.Token);
            saved.Status.Should().Be(ResultStatus.Ok);
            cancellation.IsCancellationRequested.Should().BeTrue();
        }
        var candidate = await scope.Resolve<IOptionsEditor<OptionsMcpClients>>().ReadAsync(ct);
        candidate.Value.Profiles.Should().ContainSingle();
        monitor.CurrentValue.Profiles.Should().ContainSingle();
        var changed = (await mcp.GetManagementInfoAsync(ct)).Data!;
        changed.McpEntries.Should().ContainSingle().Which.Name.Should().Be("new");

        using var deletion = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using (monitor.OnChange(_ => deletion.Cancel()))
        {
            var deleted = await mcp.DeleteExternalProfileAsync("new", changed.ProfileRevision, deletion.Token);
            deleted.Status.Should().Be(ResultStatus.Ok);
            deletion.IsCancellationRequested.Should().BeTrue();
        }
        (await mcp.GetManagementInfoAsync(ct)).Data!.McpEntries.Should().BeEmpty();
    }

    private static ExternalMcpClientProfile Valid(string name) => new()
    {
        Name = name,
        Description = "Test profile",
        Endpoint = "http://127.0.0.1:1/mcp"
    };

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
