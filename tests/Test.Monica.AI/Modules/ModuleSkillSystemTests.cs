using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.KnowledgeBase.Facades;
using Monica.AI.KnowledgeBase.Models;
using Monica.AI.KnowledgeBase.Skills;
using Monica.AI.Mcp.Services;
using Monica.AI.Mcp.Internal;
using Monica.AI.RAG.Facades;
using Monica.AI.RAG.Skills;
using Monica.AI.Services.Support;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.Results;
using Monica.Core.Skills;
using Monica.Core.Skills.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Modules;

public sealed class ModuleSkillSystemTests
{
    private const string RAG_KNOWLEDGE_SKILL = "rag-knowledge";
    private const string KNOWLEDGE_BASE_LOOKUP_SKILL = "knowledge-base-lookup";
    private const string LIST_KNOWLEDGE_BASES_TOOL = "list-knowledge-bases";
    private const string SEARCH_KNOWLEDGE_BASE_TOOL = "search-knowledge-base";

    [Fact]
    public async Task GetManagementInfoAsync_WhenKnowledgeBaseIsRegisteredWithoutRag_ShouldSkipRagKnowledgeSkill()
    {
        using var files = new FileChatStorageFixture();
        var logs = new CapturingLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            logs,
            new SkillModuleSelection(KnowledgeBase: true, Rag: false, Mcp: false));

        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);

        var ragKnowledge = info.Skills.Should().ContainSingle(skill => skill.Name == RAG_KNOWLEDGE_SKILL).Which;
        ragKnowledge.RequiredModules.Should().Equal(nameof(ModuleRAG));
        ragKnowledge.IsBuiltInEnabled.Should().BeTrue();
        ragKnowledge.DisabledReason
            .Should().Be(SkillCapabilityMessageCode.DisabledReason.RequiredModulesMissing([typeof(ModuleRAG)]));
        ragKnowledge.IsEnabled.Should().BeFalse();
        var lookup = info.Skills.Should().ContainSingle(skill => skill.Name == KNOWLEDGE_BASE_LOOKUP_SKILL).Which;
        lookup.DisabledReason.Should().BeNull();
        lookup.IsEnabled.Should().BeTrue();
        logs.Messages.Should().Contain(message => message.Contains(
            $"Skipping AI skill '{RAG_KNOWLEDGE_SKILL}' because required modules are not loaded: {nameof(ModuleRAG)}.",
            StringComparison.Ordinal));

        // Injected arguments stay out of the tool schema of both skills changed to resolve services at invocation.
        ragKnowledge.Tools.Should().ContainSingle(tool => tool.Name == SEARCH_KNOWLEDGE_BASE_TOOL).Which.Parameters
            .Select(static parameter => parameter.Name).Should().Equal("query", "userQuestion", "topK");
        lookup.Tools.Should().ContainSingle(tool => tool.Name == LIST_KNOWLEDGE_BASES_TOOL).Which.Parameters
            .Should().BeEmpty();

        // Discovery still registers and constructs both skills; only their availability is gated by the catalog.
        application.Services.GetRequiredService<RAGKnowledgeSkill>().Should().BeOfType<RAGKnowledgeSkill>();
        application.Services.GetRequiredService<KnowledgeBaseLookupSkill>().Should().BeOfType<KnowledgeBaseLookupSkill>();

        // The available skill still resolves the module-owned service when its tool runs.
        await using var scope = application.CreateScope(ct);
        var listed = await application.Services.GetRequiredService<KnowledgeBaseLookupSkill>()
            .ListAsync(scope.ServiceProvider, ct);
        using var payload = JsonDocument.Parse(listed);
        payload.RootElement.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Composition_WhenKnowledgeBaseAndMcpAreRegisteredWithoutRag_ShouldSkipRagKnowledgeMcpServer()
    {
        using var files = new FileChatStorageFixture();
        var logs = new CapturingLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            logs,
            new SkillModuleSelection(KnowledgeBase: true, Rag: false, Mcp: true));

        var catalog = application.Services.GetRequiredService<MonicaMcpCatalog>();
        application.Services.GetRequiredService<McpHostExposureState>()
            .GetRequiredSnapshot().HasExposedHttpServers.Should().BeFalse();
        catalog.FindLocalServer(KNOWLEDGE_BASE_LOOKUP_SKILL).Should().NotBeNull();
        catalog.FindLocalServer(RAG_KNOWLEDGE_SKILL).Should().BeNull();

        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
        var mcpEntry = info.McpEntries.Should().ContainSingle().Which;
        mcpEntry.Name.Should().Be(KNOWLEDGE_BASE_LOOKUP_SKILL);
        mcpEntry.McpHostExposureActive.Should().BeFalse();
        // The injected service provider is not an MCP tool argument either.
        mcpEntry.Tools.Should().ContainSingle(tool => tool.Name == LIST_KNOWLEDGE_BASES_TOOL).Which.Parameters
            .Should().BeEmpty();
        logs.Messages.Should().Contain(message => message.Contains(
            $"Skipping AI skill MCP exposure '{RAG_KNOWLEDGE_SKILL}' because required modules are not loaded: {nameof(ModuleRAG)}.",
            StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetManagementInfoAsync_WhenSkillSystemIsRegisteredWithoutKnowledgeBase_ShouldSkipKnowledgeBaseLookupSkill()
    {
        using var files = new FileChatStorageFixture();
        var logs = new CapturingLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            logs,
            new SkillModuleSelection(KnowledgeBase: false, Rag: false, Mcp: false));

        // Discovery still registers and constructs the skill; only its availability is gated by the catalog.
        application.Services.GetRequiredService<KnowledgeBaseLookupSkill>().Should().BeOfType<KnowledgeBaseLookupSkill>();

        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);

        var lookup = info.Skills.Should().ContainSingle(skill => skill.Name == KNOWLEDGE_BASE_LOOKUP_SKILL).Which;
        lookup.IsBuiltInEnabled.Should().BeTrue();
        lookup.DisabledReason
            .Should().Be(SkillCapabilityMessageCode.DisabledReason.RequiredModulesMissing([typeof(ModuleKnowledgeBase)]));
        lookup.IsEnabled.Should().BeFalse();
        logs.Messages.Should().Contain(message => message.Contains(
            $"Skipping AI skill '{KNOWLEDGE_BASE_LOOKUP_SKILL}' because required modules are not loaded: {nameof(ModuleKnowledgeBase)}.",
            StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetManagementInfoAsync_WhenRegisteredSkillDependencyIsMissing_ShouldFailExplicitly()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(
            files,
            new CapturingLoggerProvider(),
            new SkillModuleSelection(KnowledgeBase: true, Rag: false, Mcp: false, UnsatisfiedSkill: true));

        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var act = () => scope.Resolve<IAgentCapabilityService>();

        // A skill whose required modules are all loaded must not be skipped when its own dependency is missing.
        var exception = act.Should().Throw<InvalidOperationException>().Which;
        exception.Message.Should().Contain(nameof(UnsatisfiedDependency));
    }

    [Fact]
    public async Task SearchAsync_WhenRagIsRegistered_ShouldSearchThroughTheDiscoveredRagKnowledgeSkill()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            new CapturingLoggerProvider(),
            new SkillModuleSelection(KnowledgeBase: true, Rag: true, Mcp: false));

        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
        var ragKnowledge = info.Skills.Should().ContainSingle(skill => skill.Name == RAG_KNOWLEDGE_SKILL).Which;
        ragKnowledge.DisabledReason.Should().BeNull();
        ragKnowledge.IsEnabled.Should().BeTrue();

        await using var scope = application.CreateScope(ct);
        var created = await scope.Resolve<KnowledgeBaseFacade>().CreateAsync("source", "Source");
        created.Status.Should().Be(ResultStatus.Ok);
        var bound = await scope.Resolve<EmbeddingModelFacade>()
            .SetKnowledgeBaseEmbeddingModelAsync("source", "Fake", "Fake-Embeddings-384d");
        bound.Status.Should().Be(ResultStatus.Ok);

        var accessor = application.Services.GetRequiredService<AIChatRuntimeContextAccessor>();
        var selection = AIChatRuntimeContext.Empty.Set(
            KnowledgeBaseChatRuntimeContextKeys.KnowledgeSelection,
            new KnowledgeBaseSelection(["source"]));
        using (accessor.Push(selection))
        {
            var result = await application.Services.GetRequiredService<RAGKnowledgeSkill>()
                .SearchAsync("provenance", scope.ServiceProvider, ct: ct);

            using var payload = JsonDocument.Parse(result);
            payload.RootElement.GetProperty("ToolName").GetString().Should().Be(SEARCH_KNOWLEDGE_BASE_TOOL);
            payload.RootElement.GetProperty("SearchQuery").GetString().Should().Be("provenance");
            payload.RootElement.GetProperty("ResultCount").GetInt32().Should().Be(0);
        }
    }

    private static async Task<MonicaTestApplication> CreateApplicationAsync(
        FileChatStorageFixture files,
        CapturingLoggerProvider logs,
        SkillModuleSelection selection)
    {
        var root = files.Options.Value.StorageRootPath;
        Directory.CreateDirectory(root);
        return await new SkillModuleApplicationFactory(root, logs, selection)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed record SkillModuleSelection(bool KnowledgeBase, bool Rag, bool Mcp, bool UnsatisfiedSkill = false);

    private sealed class SkillModuleApplicationFactory(
        string root,
        CapturingLoggerProvider logs,
        SkillModuleSelection selection)
        : MonicaTestApplicationFactory<ModuleSkillSystemTests>
    {
        // Hosts that reference the AI assembly as a project reference discover Monica's built-in skills through
        // default type discovery. The test host narrows discovery to that assembly for the same effect.
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => [typeof(ModuleSkillSystem).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Logging.SetMinimumLevel(LogLevel.Debug);
            builder.Logging.AddProvider(logs);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(AIPermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(KnowledgeBasePermissions.Group).AllowAnonymous());
            builder.AddAuthorization(auth => auth.ForGroup(RAGPermissions.Group).AllowAnonymous());
            builder.AddAI(options => options.StorageRootPath = root);
            if (selection.KnowledgeBase)
            {
                builder.AddKnowledgeBase(options =>
                {
                    options.DocumentIndexStateStoreFilePath = Path.Combine(root, "rag", "state.json");
                    options.UploadedDocumentSourceRootPath = Path.Combine(root, "rag", "sources");
                });
            }
            else
            {
                builder.AddAISkillSystem();
            }

            if (selection.Rag)
            {
                builder.AddRAG()
                    .UseVectorStoreInMemoryProvider()
                    .AddFakeEmbeddingsModel();
            }

            if (selection.Mcp)
            {
                builder.AddMcp();
                builder.AddAuthorization(auth => auth.For(McpPermissions.Invoke).AllowAnonymous());
            }
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
            if (selection.UnsatisfiedSkill)
            {
                // The descriptors type discovery commits for one matched skill class.
                services.AddSingleton<UnsatisfiedSkill>();
                services.AddSingleton<Skill>(static serviceProvider => serviceProvider.GetRequiredService<UnsatisfiedSkill>());
            }
        }
    }

    [ExcludeFromBusinessTypeDiscovery]
    private sealed class UnsatisfiedSkill(UnsatisfiedDependency dependency) : Skill<UnsatisfiedSkill>
    {
        private object? ActivationProbe => dependency;

        public override SkillDefinition Definition { get; } = new(
            "unsatisfied-skill",
            "Test skill whose constructor dependency is never registered.",
            "Unused.");
    }

    private sealed class UnsatisfiedDependency;

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        internal IReadOnlyList<string> Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string categoryName, ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                messages.Enqueue($"[{categoryName}] {formatter(state, exception)}");
            }
        }
    }
}
