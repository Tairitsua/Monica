using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Monica.AI.Skills;
using Monica.AI.Chat.Models;
using Monica.AI.Models;
using Monica.AI.Services.Support;
using Monica.AI.Skills.Services;
using Monica.AI.Mcp.Models;
using System.Collections.Concurrent;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Mcp.Services;
using Monica.AI.Mcp.Internal;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.Skills;
using Monica.Core.Skills.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;
using Test.Monica.AI.Mcp;

namespace Test.Monica.AI.Modules;

public sealed class ModuleSkillSystemTests
{
    [Fact]
    public async Task GetManagementInfoAsync_WhenRequiredModuleIsMissing_ShouldDisableOnlyDependentSkills()
    {
        using var files = new FileChatStorageFixture();
        var logs = new CapturingLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            logs,
            new SkillModuleSelection());

        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);

        var route = info.Skills.Should().ContainSingle(skill => skill.Name == EndpointRouteSkill.NAME).Which;
        route.RequiredModules.Should().Equal(nameof(ModuleAIEndpoints));
        route.IsBuiltInEnabled.Should().BeTrue();
        route.DisabledReason
            .Should().Be(SkillCapabilityMessageCode.DisabledReason.RequiredModulesMissing([typeof(ModuleAIEndpoints)]));
        route.IsEnabled.Should().BeFalse();
        var providers = info.Skills.Should().ContainSingle(skill => skill.Name == ProviderCountSkill.NAME).Which;
        providers.DisabledReason.Should().BeNull();
        providers.IsEnabled.Should().BeTrue();
        logs.Messages.Should().Contain(message => message.Contains(
            "Skipping skill " + EndpointRouteSkill.NAME,
            StringComparison.Ordinal));

        // The service provider and cancellation token are injected, even when the skill is unavailable.
        route.Tools.Should().ContainSingle(tool => tool.Name == EndpointRouteSkill.TOOL).Which.Parameters
            .Select(static parameter => parameter.Name).Should().Equal("path");
        providers.Tools.Should().ContainSingle(tool => tool.Name == ProviderCountSkill.TOOL).Which.Parameters
            .Should().BeEmpty();

        // Discovery constructs both skills before the catalog checks their required modules.
        application.Services.GetRequiredService<EndpointRouteSkill>().Should().BeOfType<EndpointRouteSkill>();
        var counter = application.Services.GetRequiredService<ProviderCountSkill>();
        await using var scope = application.CreateScope(ct);
        counter.Count(scope.ServiceProvider, ct).Should().Be(0);
    }

    [Fact]
    public async Task Composition_WhenRequiredModuleIsMissing_ShouldSkipOnlyTheDependentMcpServer()
    {
        using var files = new FileChatStorageFixture();
        var logs = new CapturingLoggerProvider();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            logs,
            new SkillModuleSelection(Mcp: true));

        var catalog = application.Services.GetRequiredService<MonicaMcpCatalog>();
        var project = catalog.FindLocalServer("project")!;
        project.Tools.Should().ContainSingle().Which.Name.Should().Be("test_providers_count_providers");
        project.Manifest.Entries.Single(row => row.Owner == EndpointRouteSkill.NAME).Disposition
            .Should().Be(global::Monica.AI.Skills.ToolDisposition.MissingModule);
        await using var management = application.CreateScope(ct);
        var info = await management.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
        info.McpEntries.Should().ContainSingle().Which.Tools.Should().ContainSingle().Which.Parameters.Should().BeEmpty();
    }

    [Fact]
    public async Task GetManagementInfoAsync_WhenRegisteredSkillDependencyIsMissing_ShouldFailExplicitly()
    {
        using var files = new FileChatStorageFixture();
        await using var application = await CreateApplicationAsync(
            files,
            new CapturingLoggerProvider(),
            new SkillModuleSelection(UnsatisfiedSkill: true));

        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);
        var act = () => scope.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(TestContext.Current.CancellationToken);

        // A skill whose required modules are all loaded must not be skipped when its own dependency is missing.
        var exception = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        exception.Message.Should().Contain(nameof(UnsatisfiedDependency));
    }

    [Fact]
    public async Task GetManagementInfoAsync_WhenRequiredModuleIsLoaded_ShouldEnableTheDiscoveredSkill()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(
            files,
            new CapturingLoggerProvider(),
            new SkillModuleSelection(Endpoints: true));

        await using var scope = application.CreateScope(ct);
        var info = await scope.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
        var route = info.Skills.Should().ContainSingle(skill => skill.Name == EndpointRouteSkill.NAME).Which;
        route.DisabledReason.Should().BeNull();
        route.IsEnabled.Should().BeTrue();

        var skill = application.Services.GetRequiredService<EndpointRouteSkill>();
        skill.GetRoute("providers", scope.ServiceProvider, ct).Should().Be("/test-ai/providers");
    }

    [Fact]
    public async Task UseTools_ShouldShareTheCatalogWithoutMcpAndRecheckRuntimeStateForRetainedFunctions()
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(files, new CapturingLoggerProvider(),
            new SkillModuleSelection(Assistant: true));
        var source = application.Services.GetRequiredService<AssistantTools>();
        var state = application.Services.GetRequiredService<IOptionsMonitor<AgentCapabilityState>>().CurrentValue;
        var function = (await source.GetAgentToolsAsync(state, new(), ct)).OfType<AIFunction>().Should().ContainSingle().Which;
        function.Name.Should().Be("test_providers_count_providers");
        await using var scope = application.CreateScope(ct);
        var catalog = await scope.Resolve<IAgentCapabilityService>().GetManagementInfoAsync(ct);
        var native = catalog.Project(viewSkills: true, manageSkills: false, viewMcp: false, manageMcp: false)
            .NativeTools.Should().ContainSingle().Which;
        native.Name.Should().Be(function.Name);
        native.Skill.Should().Be(ProviderCountSkill.NAME);
        native.IsEnabled.Should().BeTrue();
        catalog.Project(viewSkills: false, manageSkills: false, viewMcp: true, manageMcp: true)
            .NativeTools.Should().BeEmpty();
        await function.InvokeAsync(cancellationToken: ct);
        state.SkillEntries[ProviderCountSkill.NAME] = false;
        (await source.GetAgentToolsAsync(state, new(), ct)).Should().BeEmpty();
        await Assert.ThrowsAsync<InvalidOperationException>(() => function.InvokeAsync(cancellationToken: ct).AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkillScripts_OnlyExposeVerifiedReadsInReadOnlyAndNeverDuplicateNativeMethods(bool native)
    {
        using var files = new FileChatStorageFixture();
        var ct = TestContext.Current.CancellationToken;
        await using var application = await CreateApplicationAsync(files, new CapturingLoggerProvider(),
            new SkillModuleSelection(Assistant: native, FileReader: true));
        var factory = application.Services.GetRequiredService<MonicaAgentSkillsProviderFactory>();
        var skills = application.Services.GetRequiredService<MonicaSkillCatalog>().GetAvailableSkills();
        var skill = skills.Single(item => item.Frontmatter.Name == ProviderCountSkill.NAME);
        var reader = skills.Single(item => item.Frontmatter.Name == "read-only-file-access");
        var instructions = factory.ForChat(skill, readOnly: true);
        (await instructions.GetContentAsync(ct)).Should().Contain("Count the configured providers");
        (await instructions.GetResourceAsync("reference", ct)).Should().NotBeNull();
        (await instructions.GetScriptAsync(ProviderCountSkill.TOOL, ct)).Should().BeNull();
        var ordinary = factory.ForChat(skill, readOnly: false);
        Assert.Equal(!native, await ordinary.GetScriptAsync(ProviderCountSkill.TOOL, ct) is not null);
        Assert.False(factory.CanAutoApproveScript(Script(ProviderCountSkill.NAME, ProviderCountSkill.TOOL)));
        var fileScript = await factory.ForChat(reader, readOnly: true).GetScriptAsync("list-file-roots", ct);
        Assert.Equal(!native, fileScript is not null);
        Assert.Equal(!native, factory.CanAutoApproveScript(Script(reader.Frontmatter.Name, "list-file-roots")));
        if (native)
        {
            await using var session = new ChatSession(new ChatSessionSettings("provider"), "Reads", AIChatRuntimeContext.Empty);
            session.SetAccessMode(ChatAccessMode.ReadOnly);
            var tools = await application.Services.GetRequiredService<AssistantTools>().GetAgentToolsAsync(new(), new(session), ct);
            Assert.Contains(tools, tool => tool.Name == "read_only_file_access_list_file_roots");
            Assert.All(tools, tool => Assert.StartsWith("read_only_file_access_", tool.Name, StringComparison.Ordinal));
        }

        static FunctionCallContent Script(string name, string script) => new("call", "run_skill_script",
            new Dictionary<string, object?> { ["skillName"] = name, ["scriptName"] = script });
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

    private sealed record SkillModuleSelection(bool Endpoints = false, bool Mcp = false, bool UnsatisfiedSkill = false,
        bool Assistant = false, bool FileReader = false);

    private sealed class SkillModuleApplicationFactory(
        string root,
        CapturingLoggerProvider logs,
        SkillModuleSelection selection)
        : MonicaTestApplicationFactory<ModuleSkillSystemTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ModuleSkillSystem).Assembly, typeof(ProviderCountSkill).Assembly];

        protected override Func<Type, bool> FilterDiscoveredType => McpTestApplicationFactory.IsTestSkill;

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Logging.SetMinimumLevel(LogLevel.Debug);
            builder.Logging.AddProvider(logs);
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(AIPermissions.Group).AllowAnonymous());
            builder.AddAI(options => options.StorageRootPath = root);
            var skills = builder.AddAISkillSystem();
            if (selection.FileReader) skills.AddReadOnlyFileAccessRoot("fixture", root);
            if (selection.Assistant)
                skills.UseTools(tools =>
                {
                    if (selection.FileReader) tools.IncludeSkills();
                    else tools.IncludeSkill<ProviderCountSkill>();
                });
            if (selection.Endpoints)
            {
                builder.AddAIEndpoints(options => options.RoutePrefix = "/test-ai");
            }

            if (selection.Mcp)
            {
                builder.AddMcp().Publish("project", tools => tools.IncludeSkills());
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
