using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Pages;
using Monica.JobScheduler.UI.Executions.State;
using Monica.JobScheduler.UI.State;
using Monica.JobScheduler.UI.Support;
using Monica.UI.Routing;
using Monica.UI.Icons;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleJobSchedulerUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the localized JobScheduler operational workspace.
        /// </summary>
        public ModuleRegistration<ModuleJobSchedulerUI, ModuleJobSchedulerUIOption> AddJobSchedulerUI(
            Action<ModuleJobSchedulerUIOption>? action = null)
        {
            return builder.AddModule<ModuleJobSchedulerUI, ModuleJobSchedulerUIOption>(action);
        }
    }
}

/// <summary>
/// Registers the JobScheduler definition, policy, and durable-execution user interface.
/// </summary>
public sealed class ModuleJobSchedulerUI : MonicaModule<ModuleJobSchedulerUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleJobScheduler>();
        module.Require<ModuleUIHost, ModuleUIHostOption>(static options => options.AddDestination(
            UIDestination.Create<JobExecutionsPage, ExecutionView>("jobs.executions", "Job executions",
                view => SchedulerRouteBuilder.Ledger(view), view => view.InstanceId,
                "Filter job execution history by owner, job, states and half-open time range or inspect one execution.")));
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static option => option.AddResource<JobSchedulerResource>());
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(
            static option => option.ConfigureNavigation(RegisterNavigation));
    }

    private static void RegisterNavigation(INavigationRegistryBuilder registry)
    {
        registry.AddPage<JobDefinitionCleanupPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Cleanup:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.Archive, 105)]
        });
        registry.AddPage<SchedulerOverviewPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:Overview:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.Dashboard, 99)]
        });
        registry.AddPage<JobCatalogPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:Catalog:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.Package, 100)]
        });
        registry.AddPage<JobExecutionsPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:Executions:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.Receipt, 101)]
        });
        registry.AddPage<SchedulerStatisticsPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:Statistics:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.ChartTrend, 102)]
        });
        registry.AddPage<JobDefinitionDetailPage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:JobDetail:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View]
        });
        registry.AddPage<SchedulerRuntimePage>(new()
        {
            Title = UIRegistryText.Localized<JobSchedulerResource>("Pages:Runtime:Title"),
            RequiredPermissions = [JobSchedulerPermissions.View],
            Navigation = [new(BuiltInNavigationCategoryIds.TaskScheduling, MoIcons.HeartPulse, 104)]
        });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleJobSchedulerUIOption> context)
    {
        context.Services.TryAddScoped<SchedulerTimePresentation>();
        context.Services.TryAddScoped<SchedulerOverviewPageStateFactory>();
        context.Services.TryAddScoped<JobCatalogPageStateFactory>();
        context.Services.TryAddScoped<JobDefinitionCleanupPageStateFactory>();
        context.Services.TryAddScoped<JobDefinitionDetailPageStateFactory>();
        context.Services.TryAddScoped<JobExecutionsStateFactory>();
        context.Services.TryAddScoped<SchedulerStatisticsPageStateFactory>();
        context.Services.TryAddScoped<SchedulerRuntimePageStateFactory>();
    }
}

/// <summary>
/// Configures the JobScheduler operational workspace.
/// </summary>
public sealed class ModuleJobSchedulerUIOption : ModuleOptions<ModuleJobSchedulerUI>
{
    /// <summary>
    /// Gets or sets the overview and active execution inspector refresh interval. The default is five seconds.
    /// A non-positive value disables automatic refresh. Inspectors stop polling when the execution is terminal.
    /// </summary>
    public TimeSpan AutoRefreshInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the minimum automatic refresh interval for the overview's execution timeline and analytics.
    /// The default is 30 seconds; non-positive values allow only initial, range-change and manual reads. The
    /// accepted snapshot retains its own timestamp while lightweight runtime facts refresh independently.
    /// </summary>
    public TimeSpan PulseRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets the default catalog and execution page size. The default is 20.
    /// </summary>
    public int DefaultPageSize { get; set; } = 20;
}
