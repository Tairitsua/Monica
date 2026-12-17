using Microsoft.Extensions.DependencyInjection;
using Monica.AI.UI.Localization;
using Monica.AI.UI.Pages;
using Monica.AI.UI.UIRAG.State;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// RAG UI module builder extensions.
/// </summary>
public static class ModuleRAGUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the RAG UI module.
        /// </summary>
        public ModuleRegistration<ModuleRAGUI, ModuleRAGUIOption> AddRAGUI(
            Action<ModuleRAGUIOption>? action = null)
        {
            return builder.AddModule<ModuleRAGUI, ModuleRAGUIOption>(action);
        }
    }

}

/// <summary>
/// RAG UI module.
/// Provides Blazor-based RAG debug and management interface.
/// </summary>
public class ModuleRAGUI : MonicaModule<ModuleRAGUIOption>, IUIModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleRAG>();
        module.Require<ModuleKnowledgeBaseUI>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<AIResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(
            static option => option.ConfigureNavigation(
                RegisterNavigation,
                focusScope: BuiltInNavigationCategoryIds.KnowledgeRetrieval.Value));
    }

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.AddPage<RAGManagePage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:RAGManage:Title"),
            RequiredPermissions = [RAGPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.KnowledgeRetrieval, MoIcons.ListVideo, 4)]
        });
        registry.AddPage<RAGDebugPage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:RAGDebug:Title"),
            RequiredPermissions = [RAGPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.KnowledgeRetrieval, MoIcons.TextSearch, 5)]
        });
        registry.AddPage<RAGChunkersPage>(new()
        {
            Title = UIRegistryText.Localized<AIResource>("Pages:RAGChunkers:Title"),
            RequiredPermissions = [RAGPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.KnowledgeRetrieval, MoIcons.Workflow, 6)]
        });
    }

    public override void ConfigureServices(ModuleContext<ModuleRAGUIOption> context)
    {
        context.Services.AddScoped<RAGManagePageStateFactory>();
    }
}

/// <summary>
/// RAG UI module configuration options.
/// </summary>
public class ModuleRAGUIOption : ModuleOptions<ModuleRAGUI>
{
}
