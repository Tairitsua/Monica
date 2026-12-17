using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.UI.Localization;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.State;
using Monica.UI.Shell.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleShellUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Enables the navigation shell around Console workbenches. Product layouts are unaffected.
        /// </summary>
        public ModuleRegistration<ModuleShellUI, ModuleShellUIOption> AddUIShell(
            Action<ModuleShellUIOption>? action = null)
        {
            return builder.AddModule<ModuleShellUI, ModuleShellUIOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleShellUI, ModuleShellUIOption> registration)
    {
        /// <summary>Maps root to the configured home, an authorized home candidate, or first authorized navigation entry.</summary>
        /// <remarks>Root routing belongs to the host by default.</remarks>
        public ModuleRegistration<ModuleShellUI, ModuleShellUIOption> MapRootToHome()
            => registration.Configure(options => options.RedirectRootToHome = true);

        /// <summary>
        /// Adds a route redirect emitted by the shell during endpoint mapping.
        /// </summary>
        /// <param name="fromPath">The source route.</param>
        /// <param name="toPath">The redirect target.</param>
        /// <returns>The same host-bound shell registration.</returns>
        public ModuleRegistration<ModuleShellUI, ModuleShellUIOption> AddRouteRedirect(
            string fromPath,
            string toPath)
        {
            return registration.Require<ModuleUIHost, ModuleUIHostOption>(host =>
                host.AddRouteRedirect(fromPath, toPath));
        }
    }
}

/// <summary>
/// Shell UI module.
/// Adds the optional navigation layout, shared search and home resolution to the Console document.
/// </summary>
public class ModuleShellUI : MonicaModule<ModuleShellUIOption>, IWebHostRequiredModule, IUIModule
{
    /// <summary>
    /// Declare module dependencies
    /// </summary>
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleUIConsole, ModuleUIConsoleOption>(options => options.EnableShell = true);
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            options => options.AddResource<NavigationSearchResource>());
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleShellUIOption> context)
    {
        context.Services.AddScoped<NavigationSearchCatalog>();
        context.Services.AddScoped<ShellState>();
        context.Services.AddScoped<ShellHomeResolver>();
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleShellUIOption> context)
    {
        if (!Option.RedirectRootToHome)
            return;

        context.RequireWebApplication().MapGet("/", async (HttpContext http, ShellHomeResolver resolver) =>
        {
            var href = await resolver.ResolveHrefAsync("/", http.RequestAborted);
            return href is null ? Results.NotFound() : Results.LocalRedirect(http.Request.PathBase + href);
        }).WithMetadata(new ShellRouteRedirect(null)).WithMonicaEndpoint(MonicaEndpointKind.Ui);
    }
}

/// <summary>
/// Shell UI module options.
/// </summary>
public class ModuleShellUIOption : ModuleOptions<ModuleShellUI>
{
    internal bool RedirectRootToHome { get; set; }

    /// <summary>Gets or sets the host's application-local home route.</summary>
    /// <remarks>Defaults to null, which prefers authorized concrete pages by ascending home priority, then an active root route.
    /// The host makes an explicitly configured route available to its intended users.</remarks>
    public string? HomeRoute { get; set; }

    /// <summary>
    /// Application name displayed in the shell app bar.
    /// When not configured, the shell uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? AppName { get; set; }

    /// <summary>
    /// Application identifier displayed before the version badge.
    /// When not configured, the shell uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? AppId { get; set; }

    /// <summary>
    /// Application version displayed in the shell.
    /// When not configured, the shell uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>
    /// and finally <c>v1.0</c>.
    /// </summary>
    public string? AppVersion { get; set; }

    /// <summary>
    /// Resolves the application name displayed in the shell app bar.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no explicit module value is configured and the option has not been bound to a Monica host.
    /// </exception>
    public string GetAppName() => MonicaApplicationOptions.Normalize(AppName)
                                  ?? Application.ResolveAppName(fallback: nameof(Monica));

    /// <summary>
    /// Resolves the application identifier displayed before the version badge.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no explicit module value is configured and the option has not been bound to a Monica host.
    /// </exception>
    public string GetAppId() => MonicaApplicationOptions.Normalize(AppId)
                                ?? Application.ResolveAppId();

    /// <summary>
    /// Resolves the application version displayed in the shell.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no explicit module value is configured and the option has not been bound to a Monica host.
    /// </exception>
    public string GetAppVersion() => MonicaApplicationOptions.Normalize(AppVersion)
                                     ?? Application.ResolveAppVersion(fallback: "v1.0")!;


    /// <summary>
    /// The desktop navigation layout used when the browser has no saved shell preference.
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="ShellNavigationLayout.Sidebar"/>. Appearance settings persist a browser-specific
    /// override. Both layouts use a temporary navigation drawer on narrow screens.
    /// </remarks>
    public ShellNavigationLayout DefaultNavigationLayout { get; set; } = ShellNavigationLayout.Sidebar;

    /// <summary>
    /// The maximum number of categories displayed in the top navigation bar (the excess will be placed in the "More" menu)
    /// </summary>
    public int MaxVisibleCategories { get; set; } = 10;

    /// <summary>
    /// Whether to show navigation search and enable its Ctrl/Cmd+K shortcut. Defaults to true.
    /// When no <see cref="NavBarSearchAction"/> is configured, the shell searches authorized registered navigation pages.
    /// </summary>
    public bool EnableNavBarSearch { get; set; } = true;

    /// <summary>
    /// Gets or sets the host-owned action invoked by the navigation bar search control.
    /// </summary>
    /// <remarks>
    /// When null, the shell opens its built-in registered-page search palette. A configured callback replaces that
    /// palette for both the toolbar control and Ctrl/Cmd+K. The host owns its custom dialog, routing, and cancellation.
    /// Repeated requests share the callback's incomplete task. Shell retirement observes that task to completion;
    /// the host must finish it and remains responsible for retiring any resources it creates.
    /// </remarks>
    public Func<Task>? NavBarSearchAction { get; set; }

    /// <summary>
    /// Gets or sets the host-owned action invoked by the navigation bar notifications control.
    /// </summary>
    /// <remarks>
    /// The notifications control is rendered only when this delegate is configured.
    /// </remarks>
    public Func<Task>? NavBarNotificationsAction { get; set; }

    /// <summary>
    /// Gets or sets the host-owned action invoked by the profile menu item. The item is hidden by default.
    /// </summary>
    public Func<Task>? UserProfileAction { get; set; }

    /// <summary>
    /// Gets or sets the host-owned action invoked by the user settings menu item. The item is hidden by default.
    /// </summary>
    public Func<Task>? UserSettingsAction { get; set; }

    /// <summary>
    /// Gets or sets the host-owned action invoked by the sign-out menu item. The item is hidden by default.
    /// </summary>
    public Func<Task>? UserLogoutAction { get; set; }

    /// <summary>
    /// Whether to show the language switcher
    /// </summary>
    public bool ShowLanguageSwitcher { get; set; } = true;
}
