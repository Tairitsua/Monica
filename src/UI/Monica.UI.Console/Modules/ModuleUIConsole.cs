using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Localization.Abstractions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.UI.Authorization;
using Monica.UI.Diff;
using Monica.UI.Hosting;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Monica.UI.Shared.Services;
using Monica.UI.Routing;
using Monica.UI.Shell.Support;
using Monica.UI.Shell.State;
using Monica.UI.Theming;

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
            options.AddStyleSheet(UISurface.Console, "_content/Monica.UI.Console/Monica.UI.Console.bundle.scp.css");
        });
        module.Require<ModuleClock>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(options =>
        {
            options.AddResource<SharedResource>();
            options.AddResource<PermissionResource>();
            options.AddResource<PermissionLabelResource>();
        });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleUIConsoleOption> context)
    {
        var services = context.Services;
        services.AddSingleton<MoTimeFormatter>();
        services.AddSingleton<IDiffHighlight, DiffHighlightService>();
        services.AddScoped<PermissionPresentation>();
        services.AddScoped<MoDialogs>();
        services.AddScoped<MoNotifications>();
        services.AddScoped<IBrowserStorage, BrowserStorage>();
        services.AddScoped<ThemeState>();
        services.AddScoped<IThemeState>(provider => provider.GetRequiredService<ThemeState>());
    }

    /// <inheritdoc />
    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleUIConsoleOption> context)
    {
        var navigation = context.ApplicationBuilder.ApplicationServices.GetRequiredService<INavigationRegistryBuilder>();
        ConsoleCategories.Register(navigation);
        Option.ApplyNavigation(navigation, context.Application.Modules.IsRegistered);
    }

    /// <inheritdoc />
    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterAuthorization;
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

    private readonly List<(Action<INavigationRegistryBuilder> Contribution, Type? OwnerModuleType, string? FocusScope)> _navigationContributions = [];

    /// <summary>
    /// Adds an ordered navigation contribution that the Console applies during its own web startup lifecycle.
    /// </summary>
    /// <param name="contribution">
    /// A write-only contribution that registers pages or categories through the current host's navigation builder.
    /// </param>
    /// <param name="focusScope">
    /// Optional explicit focus-mode scope shared by all pages registered in this contribution unless overridden per
    /// page. When omitted inside a module's dependency contribution, the Console derives the scope from the
    /// contributing module type (<see cref="ModuleOptions{TModule}.CurrentContributorModuleType"/>) regardless of
    /// where the callback delegate is defined, so toggling focus mode applies across every route registered by that
    /// module. Host-level contributions without an explicit <paramref name="focusScope"/> leave each page scoped to
    /// its primary route or component type. Companion UI modules that share one in-page workbench navigation bar should pass a shared scope key.
    /// </param>
    /// <remarks>
    /// UI modules should call this from their <c>Describe</c> dependency contribution. Contributions are applied in
    /// composition order before the host seals its page catalog. Disabled contributors are skipped before invocation.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown when a supplied <paramref name="focusScope"/> is empty, whitespace, or consists only of slashes.
    /// </exception>
    public void ConfigureNavigation(Action<INavigationRegistryBuilder> contribution, string? focusScope = null)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        var owner = CurrentContributorModuleType;
        var defaultFocusScope = PageDefinition.NormalizeFocusScope(focusScope) ?? owner?.FullName ?? owner?.Name;
        _navigationContributions.Add((contribution, owner, defaultFocusScope));
    }

    internal void ApplyNavigation(INavigationRegistryBuilder navigation, Func<Type, bool> isActive)
    {
        foreach (var (contribution, owner, defaultFocusScope) in _navigationContributions)
        {
            if (owner is not null && !isActive(owner)) continue;
            contribution(defaultFocusScope is null
                ? navigation
                : new ScopedNavigationRegistryBuilder(navigation, owner, defaultFocusScope));
        }
    }

    private sealed class ScopedNavigationRegistryBuilder(
        INavigationRegistryBuilder inner,
        Type? owner,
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

        public void AddPage<TPage>(PageRegistration registration) where TPage : ComponentBase
        {
            ArgumentNullException.ThrowIfNull(registration);
            inner.AddPage<TPage>(registration with
            {
                OwnerModuleType = owner,
                FocusScope = registration.FocusScope ?? defaultFocusScope
            });
        }
    }
}
