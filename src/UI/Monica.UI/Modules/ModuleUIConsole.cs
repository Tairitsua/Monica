using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Localization.Abstractions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.UI.Hosting;
using Monica.UI.Icons;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shared.Components.Markdown;
using Monica.UI.Shared.Services;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.State;
using Monica.UI.Shell.Support;
using Monica.UI.Theming;
using MudBlazor;
using MudBlazor.Services;

namespace Monica.Modules;

/// <summary>Registers the Console document and shared workbench services.</summary>
public static class ModuleUIConsoleBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Configures the Console document, navigation contributions, time display and initial theme.</summary>
        public ModuleRegistration<ModuleUIConsole, ModuleUIConsoleOption> AddUIConsole(Action<ModuleUIConsoleOption>? configure = null)
            => builder.AddModule<ModuleUIConsole, ModuleUIConsoleOption>(configure);
    }
}

/// <summary>Provides the Console surface. Workbenches require this module. AddUIShell is optional.</summary>
public class ModuleUIConsole : MonicaModule<ModuleUIConsoleOption>, IWebHostRequiredModule, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleUIHost, ModuleUIHostOption>(options =>
        {
            options.UseConsoleDocument<ConsoleDocument>();
            options.AddStyleSheet(UISurface.Console, "_content/Monica.UI/Monica.UI.bundle.scp.css");
        });
        module.Require<ModuleClock>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(options => options.AddResource<SharedResource>());
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleUIConsoleOption> context)
    {
        var services = context.Services;
        services.AddMudServices(options =>
        {
            options.SnackbarConfiguration.NormalIcon = MoIcons.CalendarDays;
            options.SnackbarConfiguration.InfoIcon = MoIcons.Info;
            options.SnackbarConfiguration.SuccessIcon = MoIcons.Success;
            options.SnackbarConfiguration.WarningIcon = MoIcons.Warning;
            options.SnackbarConfiguration.ErrorIcon = MoIcons.Error;
        });

        services.AddSingleton<MoTimeFormatter>();
        services.AddScoped<UserContextState>();
        services.AddScoped<MoDialogs>();
        services.AddScoped<MoNotifications>();
        services.AddScoped<IBrowserStorage, BrowserStorage>();
        services.AddScoped<ThemeState>();
        services.AddScoped<IThemeState>(provider => provider.GetRequiredService<ThemeState>());
        services.TryAddScoped<IMoMarkdownAssetResolver, PassThroughMarkdownAssetResolver>();
    }

    /// <inheritdoc />
    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleUIConsoleOption> context)
    {
        var navigation = context.ApplicationBuilder.ApplicationServices.GetRequiredService<INavigationRegistryBuilder>();
        ConsoleCategories.Register(navigation);
        Option.ApplyNavigation(navigation);
    }

    /// <inheritdoc />
    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterRouting;
}

/// <summary>Shared workbench defaults and page contributions, independent of the navigation layout.</summary>
public class ModuleUIConsoleOption : ModuleOptions<ModuleUIConsole>
{
    /// <summary>Initial theme when no browser preference exists. Defaults to Default.</summary>
    public MonicaThemeKind DefaultTheme { get; set; } = MonicaThemeKind.Default;

    /// <summary>Initial dark mode when no browser preference exists. Defaults to false.</summary>
    public bool DefaultDarkMode { get; set; }

    internal bool EnableShell { get; set; }

    /// <summary>
    /// Gets the shared page timestamp formats. The Clock module owns the timezone;
    /// the defaults show seconds and omit timezone suffixes. Configure before host startup.
    /// </summary>
    public MoTimeDisplayOptions TimeDisplay { get; } = new();

    private readonly List<(Action<INavigationRegistryBuilder> Contribution, string? FocusScope)> _navigationContributions = [];

    /// <summary>
    /// Adds an ordered navigation contribution that the Console applies during its own web startup lifecycle.
    /// </summary>
    /// <param name="contribution">
    /// A write-only contribution that registers pages or categories through the current host's navigation builder.
    /// </param>
    /// <param name="focusScope">
    /// Optional explicit focus-mode scope shared by all pages registered in this contribution unless overridden per
    /// page. When omitted, the Console derives the scope from the contributing module type so toggling focus mode applies
    /// across every route registered by that module. Companion UI modules that share one in-page workbench navigation
    /// bar should pass a shared scope key.
    /// </param>
    /// <remarks>
    /// UI modules should call this from their <c>Describe</c> dependency contribution. Contributions are applied in
    /// composition order before the host seals its page catalog, so direct and transitive inclusion are equivalent.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown when a supplied <paramref name="focusScope"/> is empty, whitespace, or consists only of slashes.
    /// </exception>
    public void ConfigureNavigation(Action<INavigationRegistryBuilder> contribution, string? focusScope = null)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        _navigationContributions.Add((contribution, PageDefinition.NormalizeFocusScope(focusScope)));
    }

    internal void ApplyNavigation(INavigationRegistryBuilder navigation)
    {
        foreach (var (contribution, explicitFocusScope) in _navigationContributions)
        {
            var defaultFocusScope = explicitFocusScope ?? ResolveDefaultFocusScope(contribution);
            contribution(defaultFocusScope is null
                ? navigation
                : new ScopedNavigationRegistryBuilder(navigation, defaultFocusScope));
        }
    }

    private static string? ResolveDefaultFocusScope(Action<INavigationRegistryBuilder> contribution)
    {
        var type = contribution.Method.DeclaringType;
        while (type is { DeclaringType: { } declaring } &&
               type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
        {
            type = declaring;
        }

        return type?.FullName ?? type?.Name;
    }

    private sealed class ScopedNavigationRegistryBuilder(
        INavigationRegistryBuilder inner,
        string defaultFocusScope) : INavigationRegistryBuilder
    {
        public NavigationCategoryId RegisterCategory(
            string categoryId,
            string displayName,
            int order = 0,
            NavigationCategoryId? parentId = null,
            string? icon = null,
            string? description = null) =>
            inner.RegisterCategory(categoryId, displayName, order, parentId, icon, description);

        public NavigationCategoryId RegisterLocalizedCategory<TResource>(
            string categoryId,
            string displayNameKey,
            int order = 0,
            NavigationCategoryId? parentId = null,
            string? icon = null,
            string? descriptionKey = null)
            where TResource : class, ILocalizationResource =>
            inner.RegisterLocalizedCategory<TResource>(categoryId, displayNameKey, order, parentId, icon, descriptionKey);

        public void RegisterPage<TPage>(
            string route,
            string displayName,
            string? icon = null,
            NavigationCategoryId? categoryId = null,
            bool addToNav = false,
            int navOrder = 0,
            string? requiredPermission = null,
            string? description = null,
            bool defaultFocusMode = false,
            string? focusScope = null,
            int? homePriority = null)
            where TPage : ComponentBase =>
            inner.RegisterPage<TPage>(
                route,
                displayName,
                icon,
                categoryId,
                addToNav,
                navOrder,
                requiredPermission,
                description,
                defaultFocusMode,
                focusScope ?? defaultFocusScope,
                homePriority);

        public void RegisterLocalizedPage<TPage, TResource>(
            string route,
            string displayNameKey,
            string? icon = null,
            NavigationCategoryId? categoryId = null,
            bool addToNav = false,
            int navOrder = 0,
            string? requiredPermission = null,
            string? descriptionKey = null,
            bool defaultFocusMode = false,
            string? focusScope = null,
            int? homePriority = null)
            where TPage : ComponentBase
            where TResource : class, ILocalizationResource =>
            inner.RegisterLocalizedPage<TPage, TResource>(
                route,
                displayNameKey,
                icon,
                categoryId,
                addToNav,
                navOrder,
                requiredPermission,
                descriptionKey,
                defaultFocusMode,
                focusScope ?? defaultFocusScope,
                homePriority);
    }
}
