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
using Monica.UI.Localization;
using Monica.UI.Routing;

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
        /// <remarks>Render AppRouter once in the product document and include DocumentRecovery before Blazor startup. Console pages always use their own document.</remarks>
        public ModuleRegistration<ModuleUIHost, ModuleUIHostOption> AddUIHost<TRoot>(Action<ModuleUIHostOption>? configure = null)
            where TRoot : IComponent
            => builder.AddUIHost(options =>
            {
                options.ProductDocument = typeof(TRoot);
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
        module.Require<ModuleLocalization, ModuleLocalizationOption>(options => options.AddResource<HostResource>());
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
        context.Services.AddSingleton<DocumentStyleSheets>();
        context.Services.AddSingleton<DocumentEndpoints>();
        context.Services.AddSingleton<IStartupFilter>(provider => provider.GetRequiredService<DocumentEndpoints>());
        context.Services.AddSingleton<INavigationRegistryBuilder>(provider => provider.GetRequiredService<PageRegistry>());
        context.Services.AddSingleton<IPageCatalog>(provider => provider.GetRequiredService<PageRegistry>());
        context.Services.AddSingleton<PageDiagnostics>();
        context.Services.AddCascadingAuthenticationState();
        context.Services.AddScoped<UIBrowserLifetime>();
        context.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<UIBrowserLifetime>());
        context.Services.AddScoped<CircuitPrincipalAccessor>();
        context.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<CircuitPrincipalAccessor>());
        context.Services.AddScoped<ICircuitPrincipalAccessor>(sp => sp.GetRequiredService<CircuitPrincipalAccessor>());
        context.Services.AddScoped<PermissionViewState>();
        context.Services.AddScoped<IPageAccess, PageAccessEvaluator>();
        context.Services.AddScoped<DraftNavigationGuard>();
        context.Services.AddScoped<UIDestinationNavigator>();
        context.Services.AddScoped<UICompanionHost>();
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
        var endpointPort = context.Application.ModuleSystem.MonicaEndpointPort;
        var endpoints = context.ApplicationBuilder.ApplicationServices.GetRequiredService<DocumentEndpoints>();
        context.ApplicationBuilder.Use((http, next) =>
        {
            if (DocumentNotFound.IsNavigation(http, endpointPort, Option.NotFoundExclusions))
            {
                // Razor expects an ordinary page response while rendering. Keep the original URL and set
                // the missing status when the response starts, without hiding an error or redirect.
                http.Response.OnStarting(static state =>
                {
                    var response = (HttpResponse)state;
                    if (response.StatusCode == StatusCodes.Status200OK)
                        response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }, http.Response);
                http.SetEndpoint(endpoints.NotFound);
            }
            return next(http);
        });
        context.ApplicationBuilder.UseAntiforgery();
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleUIHostOption> context)
    {
        var app = context.RequireWebApplication();
        var registry = app.Services.GetRequiredService<PageRegistry>();
        registry.Seal();
        _ = app.Services.GetRequiredService<DocumentStyleSheets>();
        foreach (var (from, to) in Option.RouteRedirects)
        {
            app.MapGet(from, () => Results.LocalRedirect(to.StartsWith("/", StringComparison.Ordinal) && !to.StartsWith("//", StringComparison.Ordinal) ? "~" + to : to))
                .WithMetadata(new RouteRedirect(to)).WithMonicaEndpoint(MonicaEndpointKind.Ui);
        }

        if (Option.ConsoleDocument is null && registry.GetRegisteredPages().Count != 0)
            throw new InvalidOperationException("Registered workbenches require a Console document.");
        MapRoot(app, registry);
    }

    private static void MapRoot(WebApplication app, PageRegistry registry)
    {
        var endpoints = app.MapRazorComponents<DocumentRoot>()
            .AddInteractiveServerRenderMode()
            .AddAdditionalAssemblies(registry.GetAdditionalAssemblies())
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
    protected override ModuleWebStage GetApplicationBuilderStage() => ModuleWebStage.AfterAuthorization;
}

/// <summary>Configures page discovery and Interactive Server hosting independently of navigation.</summary>
public class ModuleUIHostOption : ModuleOptions<ModuleUIHost>
{
    internal Dictionary<UISurface, List<Type>> Overlays { get; } = [];
    internal Dictionary<string, UIDestination> Destinations { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mounts a document-owned component beside the interactive router, independent of page and layout changes.</summary>
    public void AddOverlay<TComponent>(UISurface surface) where TComponent : IComponent
    {
        if (!Overlays.TryGetValue(surface, out var items)) Overlays.Add(surface, items = []);
        if (!items.Contains(typeof(TComponent))) items.Add(typeof(TComponent));
    }

    /// <summary>Registers an application-owned, typed deep link. Duplicate names fail during composition.</summary>
    public void AddDestination(UIDestination destination) => Destinations.Add(destination.Id, destination);

    internal List<PathString> NotFoundExclusions { get; } = ["/api", "/_blazor", "/_content", "/_framework"];

    /// <summary>Leaves missing paths under a custom API or asset prefix to the application's HTTP error handling.</summary>
    /// <remarks>Supply an application-local path beginning with a slash. The default exclusions are /api, /_blazor, /_content and /_framework.</remarks>
    public void ExcludeFromNotFoundPage(PathString prefix) => NotFoundExclusions.Add(prefix);

    internal HashSet<Assembly> PageAssemblies { get; } = [];
    internal Dictionary<string, string> RouteRedirects { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Type ProductDocument { get; set; } = typeof(ProductDocument);
    internal Type? ConsoleDocument { get; private set; }
    internal bool IsConsoleOnly => ConsoleDocument is not null && PageAssemblies.Count == 0;
    internal Dictionary<UISurface, List<string>> StyleSheets { get; } = new()
    {
        [UISurface.Product] = [],
        [UISurface.Console] = []
    };

    /// <summary>Sets the static document for registered workbenches. Called by the Console module.</summary>
    /// <remarks>Render AppRouter with the Console surface inside its interactive root. Include DocumentRecovery before Blazor startup.</remarks>
    public void UseConsoleDocument<TDocument>() where TDocument : IComponent
        => ConsoleDocument = typeof(TDocument);

    /// <summary>Identifies the document that owns the Web executable's isolated CSS bundle.</summary>
    /// <remarks>
    /// Leave this unset for a single document or when the entry assembly contributes pages, a root or
    /// the default layout to one document. Set it in a mixed host when the entry assembly contains only shared components.
    /// A conflicting declaration or ownership by both documents fails at startup. Split such styles
    /// into separate Razor libraries.
    /// </remarks>
    public UISurface? EntryStyleSheetSurface { get; set; }

    /// <summary>Adds a logical static asset to the selected document, once and in registration order.</summary>
    /// <remarks>
    /// Page libraries with Host build metadata contribute their isolated styles automatically.
    /// Register other component libraries by their actual bundle paths, including the package ID and any custom base path.
    /// The Web project's own isolated styles are assigned automatically. See <see cref="EntryStyleSheetSurface"/>.
    /// The SDK's aggregate *.styles.css can import inactive features and is rejected in mixed hosts.
    /// </remarks>
    public void AddStyleSheet(UISurface surface, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!StyleSheets[surface].Contains(path, StringComparer.Ordinal))
            StyleSheets[surface].Add(path);
    }

    /// <summary>Default layout for product pages. Defaults to a layout that renders only its body.</summary>
    /// <remarks>Native @layout declarations take precedence. Console pages select their own layout.</remarks>
    public Type DefaultLayout { get; set; } = typeof(BodyLayout);

    /// <summary>Enables routes from a host product page assembly for navigation and HTTP refresh, without requiring menu registration.</summary>
    /// <remarks>Use only for host product assemblies. Module pages must be registered individually; the host system pages are discovered automatically.</remarks>
    public void AddPageAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        PageAssemblies.Add(assembly);
    }
}
