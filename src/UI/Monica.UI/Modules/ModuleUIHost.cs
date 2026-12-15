using Microsoft.AspNetCore.Components.Server.Circuits;
using Monica.Core.Identity;
using Monica.UI.Authorization;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.UI.Hosting;
using Monica.UI.Shell.Components;
using Monica.UI.Shell.Support;

namespace Monica.Modules;

/// <summary>Composes an Interactive Server UI without requiring a business UI module.</summary>
public static class ModuleUIHostBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Uses the shared HTML document and router. No navigation shell is installed.</summary>
        public ModuleRegistration<ModuleUIHost, ModuleUIHostOption> AddUIHost(Action<ModuleUIHostOption>? configure = null)
            => builder.AddModule<ModuleUIHost, ModuleUIHostOption>(configure);

        /// <summary>Uses a host-owned document root and includes its assembly as a host product page assembly.</summary>
        /// <remarks>Use AppRouter or PageRouteView for module page admission and access checks. Render UIProviders once around the interactive router.</remarks>
        public ModuleRegistration<ModuleUIHost, ModuleUIHostOption> AddUIHost<TRoot>(Action<ModuleUIHostOption>? configure = null)
            where TRoot : IComponent
            => builder.AddUIHost(options =>
            {
                options.MapRoot = ModuleUIHost.MapRoot<TRoot>;
                options.AddPageAssembly(typeof(TRoot).Assembly);
                configure?.Invoke(options);
            });
    }

    extension(ModuleRegistration<ModuleUIHost, ModuleUIHostOption> registration)
    {
        /// <summary>Adds a local redirect mapped alongside UI endpoints. Duplicate source routes are rejected.</summary>
        public ModuleRegistration<ModuleUIHost, ModuleUIHostOption> AddRouteRedirect(string fromPath, string toPath)
            => registration.Configure(options => options.RouteRedirects.Add(fromPath, toPath));
    }
}

/// <summary>Owns Razor hosting, static assets, page discovery, and one endpoint mapping per host.</summary>
public class ModuleUIHost : MonicaModule<ModuleUIHostOption>, IWebHostRequiredModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleUI>();
        module.Require<ModuleAuthorization>();
    }

    /// <inheritdoc />
    public override void ConfigureBuilder(ModuleBuilderContext<ModuleUIHostOption> context)
    {
        if (context.HostApplicationBuilder is WebApplicationBuilder builder && !builder.Environment.IsProduction())
        {
            builder.WebHost.UseStaticWebAssets();
        }
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleUIHostOption> context)
    {
        if (!typeof(LayoutComponentBase).IsAssignableFrom(Option.DefaultLayout))
        {
            throw new InvalidOperationException("The default UI layout must derive from LayoutComponentBase.");
        }

        var debugMode = context.Application.Application.DebugMode;
        context.Services.AddRazorComponents()
            .AddInteractiveServerComponents(options => options.DetailedErrors = debugMode)
            .AddHubOptions(options => options.EnableDetailedErrors = debugMode);
        context.Services.AddOptions<RazorComponentsServiceOptions>()
            // ASP.NET Core initializes this value in post-configuration from its own configuration key.
            .PostConfigure(options => options.DetailedErrors = debugMode)
            .Validate(options => options.DetailedErrors == debugMode,
                "Razor DetailedErrors must match the frozen Application:DebugMode policy.")
            .ValidateOnStart();
        context.Services.AddOptions<CircuitOptions>()
            .Validate(options => options.DetailedErrors == debugMode,
                "Circuit DetailedErrors must match the frozen Application:DebugMode policy.")
            .ValidateOnStart();
        context.Services.AddSingleton<PageRegistry>();
        context.Services.AddSingleton<INavigationRegistryBuilder>(provider => provider.GetRequiredService<PageRegistry>());
        context.Services.AddSingleton<IPageCatalog>(provider => provider.GetRequiredService<PageRegistry>());
        context.Services.AddCascadingAuthenticationState();
        context.Services.AddScoped<CircuitPrincipalAccessor>();
        context.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<CircuitPrincipalAccessor>());
        context.Services.AddScoped<ICircuitPrincipalAccessor>(sp => sp.GetRequiredService<CircuitPrincipalAccessor>());
        context.Services.AddScoped<PermissionViewState>();
        context.Services.AddScoped<PageAccessEvaluator>();
    }

    /// <inheritdoc />
    public override void ConfigureApplicationBuilder(WebModuleContext<ModuleUIHostOption> context)
    {
        var registry = context.ApplicationBuilder.ApplicationServices.GetRequiredService<PageRegistry>();
        foreach (var assembly in Option.PageAssemblies)
        {
            registry.AddHostPageAssembly(assembly);
        }

        context.RequireWebApplication().MapStaticAssets().WithMonicaEndpoint(MonicaEndpointKind.StaticAsset);
        context.ApplicationBuilder.UseAntiforgery();
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleUIHostOption> context)
    {
        var app = context.RequireWebApplication();
        var registry = app.Services.GetRequiredService<PageRegistry>();
        registry.Seal();
        foreach (var (from, to) in Option.RouteRedirects)
        {
            app.MapGet(from, () => Results.LocalRedirect(to.StartsWith("/", StringComparison.Ordinal) && !to.StartsWith("//", StringComparison.Ordinal) ? "~" + to : to))
                .WithMetadata(new ShellRouteRedirect(to)).WithMonicaEndpoint(MonicaEndpointKind.Ui);
        }

        Option.MapRoot(app, registry);
    }

    internal static void MapRoot<TRoot>(WebApplication app, PageRegistry registry) where TRoot : IComponent
    {
        var assemblies = registry.GetAdditionalAssemblies()
            .Append(typeof(AppShell).Assembly)
            .Where(static assembly => assembly != typeof(TRoot).Assembly)
            .ToArray();

        var endpoints = app.MapRazorComponents<TRoot>()
            .AddInteractiveServerRenderMode()
            .AddAdditionalAssemblies(assemblies)
            .WithMonicaEndpoint(MonicaEndpointKind.Ui);

        endpoints.Add(endpoint =>
        {
            if (endpoint.Metadata.OfType<ComponentTypeMetadata>().LastOrDefault() is { } component
                && !registry.IsComponentEnabled(component.Type))
            {
                endpoint.Metadata.Add(new SuppressMatchingMetadata());
            }
        });
    }

    /// <inheritdoc />
    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterRouting;
}

/// <summary>Configures page discovery and Interactive Server hosting independently of navigation.</summary>
public class ModuleUIHostOption : ModuleOptions<ModuleUIHost>
{
    internal HashSet<Assembly> PageAssemblies { get; } = [];
    internal Dictionary<string, string> RouteRedirects { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Type? CatalogPageLayout { get; set; }
    internal Action<WebApplication, PageRegistry> MapRoot { get; set; } = ModuleUIHost.MapRoot<AppShell>;

    /// <summary>Default layout for product pages. Defaults to a layout that renders only its body.</summary>
    /// <remarks>Native @layout declarations take precedence. Shell-registered destinations use the Shell layout.</remarks>
    public Type DefaultLayout { get; set; } = typeof(BodyLayout);

    /// <summary>Enables routes from a host product page assembly for navigation and HTTP refresh, without requiring menu registration.</summary>
    /// <remarks>Use only for host product assemblies. Module pages must be registered individually; Monica.UI is discovered automatically.</remarks>
    public void AddPageAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        PageAssemblies.Add(assembly);
    }
}
