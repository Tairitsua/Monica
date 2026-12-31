using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.AI.Assistant.UI.Conversation;
using Monica.AI.Abstractions;
using Monica.AI.Assistant.UI;
using Monica.AI.Assistant.UI.Localization;
using Monica.AI.Chat.Services;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Markdown;

namespace Monica.Modules;

/// <summary>Embeds native assistant conversations into a UI host.</summary>
public static class AIAssistantRegistration
{
    /// <summary>Mounts the assistant in Product and Console documents. Configure a chat provider and
    /// grant AI.Chat. Neither the Console nor an MCP endpoint is required.</summary>
    public static ModuleRegistration<ModuleAIAssistant, ModuleAIAssistantOption> AddAIAssistant(
        this IMonicaBuilder builder, Action<ModuleAIAssistantOption>? configure = null) =>
        builder.AddModule<ModuleAIAssistant, ModuleAIAssistantOption>(configure);
}

/// <summary>Document UI and turn-scoped navigation tools for Assistant.</summary>
public sealed class ModuleAIAssistant : MonicaModule<ModuleAIAssistantOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAI>();
        module.Require<ModuleSkillSystem>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(static options => options.AddResource<AssistantResource>());
        module.Require<ModuleUIHost, ModuleUIHostOption>(static options =>
        {
            foreach (var surface in new[] { UISurface.Product, UISurface.Console })
            {
                options.AddOverlay<MoAssistant>(surface);
                foreach (var path in MoContentAssets.StyleSheets) options.AddStyleSheet(surface, path);
            }
        });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleAIAssistantOption> context)
    {
        context.Services.TryAddScoped<ChatSurfaceState>();
        context.Services.AddScoped<AssistantContext>();
        context.Services.AddScoped<IChatTurnContextSource>(s => s.GetRequiredService<AssistantContext>());
        context.Services.AddSingleton<IAIChatAgentContributor, AssistantContributor>();
    }
}

/// <summary>Defaults for new embedded conversations. Existing sessions retain their own model settings.</summary>
public sealed class ModuleAIAssistantOption : ModuleOptions<ModuleAIAssistant>
{
    /// <summary>Provider for new sessions. Defaults to the host's selected chat provider.</summary>
    public string? ProviderId { get; set; }
    /// <summary>Model for new sessions. Defaults to the provider's selected model.</summary>
    public string? ModelName { get; set; }
    /// <summary>Optional application instructions applied when starting an assistant conversation.</summary>
    public string? SystemPrompt { get; set; }
    /// <summary>Additional source-specific mappings for application objects.</summary>
    public List<AssistantObservation> Observations { get; } = [];
}
