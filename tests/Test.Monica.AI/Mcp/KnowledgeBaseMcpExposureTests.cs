using System.Reflection;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Facades;
using Monica.AI.KnowledgeBase.Facades;
using Monica.AI.KnowledgeBase.Skills;
using Monica.AI.Mcp.Internal;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

public sealed class KnowledgeBaseMcpExposureTests
{
    private const string SKILL_NAME = "knowledge-base-lookup";
    private const string MCP_SERVER_NAME = "knowledge-base-lookup";
    private const string LIST_TOOL_NAME = "list-knowledge-bases";
    private const string KNOWLEDGE_BASE_NAME = "Internal product handbook";

    [Fact]
    public async Task McpEndpoint_WhenHostHasNotEnabledExposure_ShouldHideAndRejectKnowledgeBaseTools()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new KnowledgeBaseMcpTestApplicationFactory(files.Options.Value.StorageRootPath);
        await using var application = await factory.CreateAsync(cancellationToken: ct);
        await SeedKnowledgeBaseAsync(application);

        var tools = await WithMcpClientAsync(
            application,
            async (client, token) => await client.ListToolsAsync(cancellationToken: token),
            ct);
        Func<Task<CallToolResult>> call = () => WithMcpClientAsync(
            application,
            async (client, token) => await client.CallToolAsync(LIST_TOOL_NAME, cancellationToken: token),
            ct);

        tools.Should().BeEmpty("a skill that reads host data stays hidden until the host opts in");
        var rejection = await call.Should().ThrowAsync<McpProtocolException>(
            "a hidden tool must be rejected before its implementation runs");
        rejection.Which.ErrorCode.Should().Be(McpErrorCode.InvalidParams,
            "an unavailable tool is rejected as a request error instead of failing inside its implementation");
        rejection.Which.Message.Should().NotContain(KNOWLEDGE_BASE_NAME);
    }

    [Fact]
    public async Task McpEndpoint_WhenHostEnablesExposureAndRestarts_ShouldServeKnowledgeBaseTools()
    {
        using var files = new FileChatStorageFixture();
        var root = files.Options.Value.StorageRootPath;
        var ct = TestContext.Current.CancellationToken;
        var factory = new KnowledgeBaseMcpTestApplicationFactory(root);

        await using (var enabling = await factory.CreateAsync(cancellationToken: ct))
        {
            await SeedKnowledgeBaseAsync(enabling);
            (await McpEntryAsync(enabling, ct)).McpHostExposureActive.Should().BeFalse();

            await using (var scope = enabling.CreateScope(ct))
            {
                var enabled = await scope.Resolve<AgentCapabilityFacade>()
                    .SetSkillMcpServerEnabledAsync(SKILL_NAME, true, ct);
                enabled.Status.Should().Be(ResultStatus.Ok);
            }

            // Host startup captures the exposure, so the running host keeps hiding the tools until it restarts.
            (await McpEntryAsync(enabling, ct)).McpHostExposureActive.Should().BeFalse(
                "an exposure change takes effect on the next host startup");
            var beforeRestart = await WithMcpClientAsync(
                enabling,
                async (client, token) => await client.ListToolsAsync(cancellationToken: token),
                ct);
            beforeRestart.Should().BeEmpty("an exposure change takes effect on the next host startup");
        }

        await using var restarted = await factory.CreateAsync(cancellationToken: ct);
        (await McpEntryAsync(restarted, ct)).McpHostExposureActive.Should().BeTrue();
        var tools = await WithMcpClientAsync(
            restarted,
            async (client, token) => await client.ListToolsAsync(cancellationToken: token),
            ct);
        var content = await WithMcpClientAsync(
            restarted,
            async (client, token) =>
            {
                var result = await client.CallToolAsync(LIST_TOOL_NAME, cancellationToken: token);
                return string.Join(
                    Environment.NewLine,
                    result.Content.OfType<TextContentBlock>().Select(static block => block.Text));
            },
            ct);

        tools.Select(static tool => tool.Name).Should().Contain(LIST_TOOL_NAME);
        content.Should().Contain(KNOWLEDGE_BASE_NAME);
    }

    [Fact]
    public async Task HostStartup_WhenLaterHostedServicesStart_ShouldHaveCapturedSkillMcpExposure()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        var factory = new KnowledgeBaseMcpTestApplicationFactory(
            files.Options.Value.StorageRootPath,
            services => services.AddSingleton<IHostedService>(serviceProvider =>
                new StartupCaptureProbe(serviceProvider.GetServices<IConfigureOptions<McpServerOptions>>())));
        await using var application = await factory.CreateAsync(cancellationToken: ct);

        var probe = application.Services.GetServices<IHostedService>().OfType<StartupCaptureProbe>().Single();
        probe.CapturedWhenLaterServicesStart.Should().BeTrue(
            "MCP requests are gated by the exposure snapshot, which must be taken before the host finishes starting");
    }

    private static async Task<AgentCapabilityEntryInfo> McpEntryAsync(
        MonicaTestApplication application,
        CancellationToken ct)
    {
        await using var scope = application.CreateScope(ct);
        var management = await scope.Resolve<AgentCapabilityFacade>().GetManagementInfoAsync(ct);
        management.Status.Should().Be(ResultStatus.Ok);
        management.Data.Should().NotBeNull();
        return management.Data!.McpEntries.Should().ContainSingle(entry => entry.Name == MCP_SERVER_NAME).Which;
    }

    private static async Task SeedKnowledgeBaseAsync(MonicaTestApplication application)
    {
        await using var scope = application.CreateScope();
        var created = await scope.Resolve<KnowledgeBaseFacade>().CreateAsync("handbook", KNOWLEDGE_BASE_NAME);
        created.Status.Should().Be(ResultStatus.Ok);
        created.Data.Should().NotBeNull();
    }

    private static async Task<T> WithMcpClientAsync<T>(
        MonicaTestApplication application,
        Func<McpClient, CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        using var httpClient = ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();
        await using var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Name = "knowledge-base-exposure-test",
                Endpoint = new Uri(httpClient.BaseAddress!, new ModuleMcpOption().CreateHttpEndpointPath(MCP_SERVER_NAME)),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            httpClient,
            ownsHttpClient: false);
        await using var client = await McpClient.CreateAsync(transport, loggerFactory: null, cancellationToken: ct);

        return await action(client, ct);
    }

    /// <summary>
    /// A hosted service registered after the module-owned ones. Its start runs on the starting thread after host
    /// startup has moved past the MCP service, without yielding to the thread pool.
    /// </summary>
    private sealed class StartupCaptureProbe(IEnumerable<IConfigureOptions<McpServerOptions>> configurators)
        : IHostedService
    {
        public bool? CapturedWhenLaterServicesStart { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            CapturedWhenLaterServicesStart = configurators.OfType<McpServerOptionsConfigurator>().Single()
                .HasCapturedStartupState;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class KnowledgeBaseMcpTestApplicationFactory(string root, Action<IServiceCollection>? configureServices = null)
        : MonicaTestApplicationFactory<KnowledgeBaseMcpExposureTests>
    {
        // The default test scope only scans the test assembly; the built-in skill under test lives in the production assembly.
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => [typeof(KnowledgeBaseLookupSkill).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAI(options => options.StorageRootPath = root);
            builder.AddKnowledgeBase(options =>
            {
                options.DocumentIndexStateStoreFilePath = Path.Combine(root, "rag", "state.json");
                options.UploadedDocumentSourceRootPath = Path.Combine(root, "rag", "sources");
            });

            // Discovering the production assembly also registers the RAG skill, whose dependencies the RAG module owns.
            builder.AddRAG(options => options.ChunkerRoutingStoreFilePath = Path.Combine(root, "rag", "routes.json"))
                .UseVectorStoreInMemoryProvider();
            builder.AddMcp(options => options.ExternalMcpClientProfileStoreFilePath =
                Path.Combine(root, "external_mcp_clients.json"));
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            configureServices?.Invoke(services);
        }
    }
}
