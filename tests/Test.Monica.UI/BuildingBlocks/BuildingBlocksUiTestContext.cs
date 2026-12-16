using Monica.UI.Hosting;
using Monica.UI.Shared.Components.Dialogs;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.Core.Results;
using Monica.BuildingBlocks.UI.Localization;
using Monica.BuildingBlocks.UI.UIBuildingBlocks.Services;
using Monica.BuildingBlocks.Models;
using Monica.Testing.Localization;

namespace Test.Monica.UI.BuildingBlocks;

internal sealed class BuildingBlocksUiTestContext : BunitContext
{
    internal BuildingBlocksUiTestContext(IBuildingBlocksUiDataSource dataSource)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddScoped<UIBrowserLifetime>();
        Services.AddScoped<MoNotifications>();
        Services.AddOptions<global::Monica.Modules.ModuleUIConsoleOption>();
        Services.AddOptions<global::Monica.Modules.ModuleClockOption>();
        Services.AddSingleton<global::Monica.UI.Shared.Services.MoTimeFormatter>();
        Services.AddSingleton<IStringLocalizer<BuildingBlocksResource>, EchoStringLocalizer<BuildingBlocksResource>>();
        Services.AddSingleton(dataSource);
        Services.AddScoped<BuildingBlocksSession>();
        Services.AddSingleton<IStringLocalizer<global::Monica.UI.Localization.SharedResource>, EchoStringLocalizer<global::Monica.UI.Localization.SharedResource>>();
        SetRendererInfo(new Microsoft.AspNetCore.Components.RendererInfo("Server", true));
    }
}

internal sealed class StubBuildingBlocksUiDataSource(
    Result<BuildingBlockDashboardSnapshot> dashboardResult,
    Result<BuildingBlockDetail>? detailResult = null)
    : IBuildingBlocksUiDataSource
{
    public Task<Result<BuildingBlockDashboardSnapshot>> GetDashboardAsync()
    {
        return Task.FromResult(dashboardResult);
    }

    public Task<Result<BuildingBlockDetail>> GetDetailAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return detailResult is not null
            ? Task.FromResult(detailResult)
            : Task.FromResult(Result.Failure<BuildingBlockDetail>("No detail configured."));
    }
}
