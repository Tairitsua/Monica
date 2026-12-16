using Monica.Core.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Monica.UI.Icons;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.UI.UIDiffHighlight.Facades;
using Monica.UI.UIDiffHighlight.Models;
using Monica.Utilities.UI.Localization;
using Monica.Utilities.UI.Pages;
using Monica.UI.Shell.Models;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleDiffHighlightUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the text comparison page and its optional minimal API.
        /// </summary>
        public ModuleRegistration<ModuleDiffHighlightUI, ModuleDiffHighlightUIOption> AddDiffHighlightUI(
            Action<ModuleDiffHighlightUIOption>? action = null)
        {
            return builder.AddModule<ModuleDiffHighlightUI, ModuleDiffHighlightUIOption>(action);
        }
    }
}

/// <summary>
/// Registers the text comparison workbench and its HTTP endpoints.
/// </summary>
public class ModuleDiffHighlightUI : MonicaModule<ModuleDiffHighlightUIOption>, IUIModule, IWebModule
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleDiffHighlight>();
        module.Require<ModuleResultEnvelope>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<DiffHighlightResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(static option =>
            option.ConfigureNavigation(static registry =>
            {
                var category = registry.RegisterLocalizedCategory<DiffHighlightResource>(
                    "Monica.UI.TextDiff", "Navigation:Category", 50,
                    parentId: BuiltInNavigationCategoryIds.Debug,
                    icon: MoIcons.Columns);

                registry.RegisterLocalizedPage<DiffHighlightPage, DiffHighlightResource>(
                    DiffHighlightPage.DIFF_HIGHLIGHT_URL,
                    "Pages:DiffHighlight:Title",
                    MoIcons.Columns,
                    category,
                    addToNav: true,
                    navOrder: 60,
                    requiredPermission: DiffHighlightPermissions.View);
            }));
    }

    /// <summary>
    /// Registers the diff highlight minimal API endpoints.
    /// </summary>
    /// <param name="context">The typed web composition context.</param>
    public override void ConfigureEndpoints(WebModuleContext<ModuleDiffHighlightUIOption> context)
    {
        UseEndpoints(context, endpoints =>
        {
            var tagName = Option.GetApiGroupName();

            endpoints.MapPost("/diff-highlight", async (DiffHighlightRequest request, DiffHighlightFacade service) =>
            {
                var result = await service.HighlightAsync(request.OldText, request.NewText, request.Options);
                return result.GetResponse();
            })
            .RequirePermission(DiffHighlightPermissions.View)
            .WithName("文本差异对比")
            .WithTags(tagName)
            .WithSummary("执行文本差异对比并生成高亮结果")
            .WithDescription("比较两个文本并生成带高亮的差异结果，支持多种输出格式");

            endpoints.MapPost("/diff-highlight/statistics", async (DiffHighlightRequest request, DiffHighlightFacade service) =>
            {
                var result = await service.GetStatisticsAsync(request.OldText, request.NewText, request.Options);
                return result.GetResponse();
            })
            .RequirePermission(DiffHighlightPermissions.View)
            .WithName("获取差异统计信息")
            .WithTags(tagName)
            .WithSummary("获取文本差异统计信息")
            .WithDescription("获取两个文本之间的差异统计数据，如新增行数、删除行数等");

            endpoints.MapPost("/diff-highlight/identical", async (DiffHighlightRequest request, DiffHighlightFacade service) =>
            {
                var result = await service.IsIdenticalAsync(request.OldText, request.NewText, request.Options);
                return result.GetResponse();
            })
            .RequirePermission(DiffHighlightPermissions.View)
            .WithName("检查文本相同性")
            .WithTags(tagName)
            .WithSummary("检查两个文本是否相同")
            .WithDescription("快速检查两个文本是否完全相同（考虑配置的忽略选项）");
        });
    }
}

/// <summary>
/// Controls the workbench API. By default it follows the host minimal API setting.
/// </summary>
public class ModuleDiffHighlightUIOption : MinimalApiModuleOptions<ModuleDiffHighlightUI>
{
}

/// <summary>
/// Request payload for diff highlight endpoints.
/// </summary>
public class DiffHighlightRequest
{
    /// <summary>
    /// Original text.
    /// </summary>
    public string OldText { get; set; } = string.Empty;

    /// <summary>
    /// Updated text.
    /// </summary>
    public string NewText { get; set; } = string.Empty;

    /// <summary>
    /// Diff options.
    /// </summary>
    public DiffHighlightOptions? Options { get; set; }
}
