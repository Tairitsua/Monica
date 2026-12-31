using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Markdown;
using Monica.AI.Chat.Abstractions;
using Monica.AI.UI.Localization;
using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Assistant.UI.Localization;
using Monica.AI.UI.Pages;
using Monica.AI.UI.Chat.State;
using Monica.AI.UI.Chat.Support;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.Routing;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// AI UI module registration extension method
/// </summary>
public static class ModuleAIUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the AI Console for chat, provider settings, skills, MCP and tool inspection.
        /// </summary>
        public ModuleRegistration<ModuleAIUI, ModuleAIUIOption> AddAIUI(
            Action<ModuleAIUIOption>? action = null)
        {
            return builder.AddModule<ModuleAIUI, ModuleAIUIOption>(action);
        }
    }

}

/// <summary>
/// AI UI module implementation
/// Provides an AI chat interface based on Blazor
/// </summary>
public class ModuleAIUI : MonicaModule<ModuleAIUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAI>();
        module.Require<ModuleSkillSystem>();
        module.Require<ModuleMcp>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option =>
            {
                option.AddResource<AIResource>();
                option.AddResource<AssistantResource>();
            });
        module.Require<ModuleUIHost, ModuleUIHostOption>(static options =>
        {
            options.AddStyleSheet(UISurface.Console, "_content/Monica.AI.Assistant.UI/Monica.AI.Assistant.UI.bundle.scp.css");
            foreach (var path in MoContentAssets.StyleSheets)
                options.AddStyleSheet(UISurface.Console, path);
        });
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
        {
            option.ConfigureNavigation(RegisterNavigation);
        });
    }

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.AddPage<ChatPage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:AIChat:Title"),
            RequiredPermissions = [AIPermissions.Chat],
            Navigation = [new(BuiltInNavigationCategoryIds.AI, MoIcons.Bot, 1)]
        });
        registry.AddPage<ProviderManagePage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Workspace:Providers"),
            RequiredPermissions = [AIPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.AI, MoIcons.Network, 2)]
        });
        registry.AddPage<SkillManagePage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:AISkills:Title"),
            RequiredPermissions = [AIPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.AI, MoIcons.Puzzle, 3)]
        });
        registry.AddPage<McpManagePage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:AIMcp:Title"),
            RequiredPermissions = [McpPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.AI, MoIcons.Workflow, 4)]
        });
        registry.AddPage<ToolCatalogPage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:AITools:Title"),
            RequiredPermissions = [AIPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.AI, MoIcons.Wrench, 5)]
        });
    }

    public override void ConfigureServices(ModuleContext<ModuleAIUIOption> context)
    {
        context.Services.TryAddScoped<ChatSurfaceState>();
        context.Services.AddScoped<Monica.AI.UI.Shared.Support.AIWorkspaceProbeJournal>();
        context.Services.AddScoped<Monica.AI.UI.Shared.Support.AIWorkspacePublications>();
        context.Services.AddScoped<ChatPageStateFactory>();
    }
}

/// <summary>
/// AI UI module configuration options
/// </summary>
public class ModuleAIUIOption : ModuleOptions<ModuleAIUI>
{
    /// <summary>
    /// Enable Markdown rendering
    /// </summary>
    public bool EnableMarkdown { get; set; } = true;

    /// <summary>
    /// Show provider selector
    /// </summary>
    public bool ShowProviderSelector { get; set; } = true;

    /// <summary>
    /// Show session list
    /// </summary>
    public bool ShowSessionList { get; set; } = true;

    /// <summary>
    /// Default system prompt (overrides backend setting)
    /// </summary>
    public string? DefaultSystemPrompt { get; set; }

    /// <summary>
    /// Optional total operation timeout in milliseconds. The default is zero (no UI deadline),
    /// allowing long reasoning and multi-tool runs. Provider request timeouts still apply independently.
    /// </summary>
    public int RequestTimeoutMs { get; set; }

    /// <summary>
    /// Enable auto-scroll to bottom on new messages
    /// </summary>
    public bool EnableAutoScroll { get; set; } = true;
}
