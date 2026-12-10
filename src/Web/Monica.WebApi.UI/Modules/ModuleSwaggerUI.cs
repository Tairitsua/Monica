using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.WebApi.UI.Localization;
using Monica.WebApi.UI.UISwagger.Models;
using Monica.WebApi.UI.UISwagger.Support;
using Monica.UI.Icons;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.WebApi.Swagger;
using Monica.WebApi.UI.Pages;
using Monica.WebApi.UI.UISwagger.Services;
using Monica.WebApi.Swagger.Abstractions;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleSwaggerUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds the controlled Blazor OpenAPI workbench. Standalone focus mode is the default.
        /// </summary>
        /// <remarks>
        /// Composes Swagger generation, localization, interactive UI hosting and the Shell. Non-Development hosts
        /// must configure operational authorization. Executables need RequiresAspNetWebAssets enabled.
        /// </remarks>
        public ModuleRegistration<ModuleSwaggerUI, ModuleSwaggerUIOption> AddSwaggerUI(
            Action<ModuleSwaggerUIOption>? action = null)
        {
            return builder.AddModule<ModuleSwaggerUI, ModuleSwaggerUIOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleSwaggerUI, ModuleSwaggerUIOption> registration)
    {
        /// <summary>
        /// Redirects the application root route to the default <c>/swagger</c> UI path through the shell.
        /// </summary>
        /// <returns>The same host-bound registration.</returns>
        public ModuleRegistration<ModuleSwaggerUI, ModuleSwaggerUIOption> SetAsRootRoute()
        {
            registration.Require<ModuleShellUI, ModuleShellUIOption>()
                .AddRouteRedirect("/", SwaggerRoutes.DEFAULT_ROUTE);
            return registration;
        }

        /// <summary>
        /// Adds a caller-named destination to the standalone Swagger toolbar.
        /// </summary>
        /// <param name="name">Caller-owned literal link text.</param>
        /// <param name="path">Application-root path or absolute HTTP/HTTPS URL.</param>
        /// <param name="description">Optional caller-owned tooltip.</param>
        /// <param name="order">Display order; smaller values appear first. Defaults to zero.</param>
        public ModuleRegistration<ModuleSwaggerUI, ModuleSwaggerUIOption> AddNavigationButton(
            string name,
            string path,
            string? description = null,
            int order = 0)
        {
            return registration.Configure(option => option.NavigationButtons.Add(new SwaggerNavigationButton
            {
                Name = name,
                Path = path,
                Description = description,
                Order = order
            }));
        }
    }
}

/// <summary>Controls the initial Shell chrome around the workbench.</summary>
public enum SwaggerUiChromeMode
{
    /// <summary>Initially hide Shell navigation; it can be restored at runtime.</summary>
    Standalone,
    /// <summary>Initially show Shell navigation.</summary>
    Shell
}

/// <summary>Composes the controlled OpenAPI workbench and its shared document access policy.</summary>
public class ModuleSwaggerUI : MonicaModule<ModuleSwaggerUIOption>, IWebHostRequiredModule, IUIModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleSwagger>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static options => options.AddResource<SwaggerUiResource>());
        module.Require<ModuleShellUI, ModuleShellUIOption>(options => options.ConfigureNavigation(registry =>
        {
            var focus = Option.ChromeMode == SwaggerUiChromeMode.Standalone;
            registry.RegisterLocalizedPage<UISwaggerPage, SwaggerUiResource>(SwaggerRoutes.DEFAULT_ROUTE, "Page:Title",
                icon: MoIcons.Book, categoryId: BuiltInNavigationCategoryIds.Documentation,
                addToNav: Option.AddToNavigation, accessPolicyType: typeof(OperationalPageAccessPolicy<ModuleSwaggerUIOption>),
                defaultFocusMode: focus);
            registry.RegisterLocalizedPage<UISwaggerPage, SwaggerUiResource>(SwaggerRoutes.DEFAULT_ROUTE + "/{DocumentName}", "Page:Title",
                accessPolicyType: typeof(OperationalPageAccessPolicy<ModuleSwaggerUIOption>), defaultFocusMode: focus);
        }));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleSwaggerUIOption> context)
    {
        context.Services.AddScoped<OperationalPageAccessPolicy<ModuleSwaggerUIOption>>();
        context.Services.AddScoped<ISwaggerEndpointAccessAuthorizer, SwaggerEndpointAccessAuthorizer>();
        context.Services.AddSingleton<SwaggerDocumentProjector>();
        context.Services.AddSingleton<SwaggerCrossDocumentIndex>();
        context.Services.AddScoped<SwaggerWorkbenchSession>();
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleSwaggerUIOption> context)
    {
        context.RequireWebApplication().MapGet(SwaggerRoutes.DEFAULT_ROUTE + "/index.html",
            (HttpContext http) => Results.LocalRedirect(
                $"{http.Request.PathBase}{SwaggerRoutes.DEFAULT_ROUTE}{http.Request.QueryString}"))
            .WithMonicaEndpoint(MonicaEndpointKind.Ui);
    }
}

/// <summary>Configures the OpenAPI workbench's initial chrome, access and browser-session behavior.</summary>
public class ModuleSwaggerUIOption : ModuleOptions<ModuleSwaggerUI>, IOperationalPageAccessOptions
{
    /// <summary>Initial chrome state. Defaults to standalone focus mode.</summary>
    public SwaggerUiChromeMode ChromeMode { get; set; } = SwaggerUiChromeMode.Standalone;

    /// <summary>Whether to add the workbench to Shell navigation. Defaults to true.</summary>
    public bool AddToNavigation { get; set; } = true;

    /// <summary>Opts in to tab-scoped sessionStorage for authorization credentials. Default is circuit memory only.</summary>
    public bool PersistAuthorization { get; set; }

    /// <summary>Optional policy override for both workbench routes and raw OpenAPI JSON.</summary>
    public string? AuthorizationPolicyOverride { get; set; }

    /// <summary>Initially display paths rather than operation titles in the tree.</summary>
    public bool DefaultShowPathInTree { get; set; }

    /// <summary>Maximum UTF-8 byte size of a complete inline response. Larger text responses return a preview of at most 64 KiB and remain available as downloads.</summary>
    public int MaxInlineResponseBytes { get; set; } = 1_572_864;

    /// <summary>Caller-owned toolbar links; disabled links are omitted and enabled links are ordered by Order.</summary>
    public List<SwaggerNavigationButton> NavigationButtons { get; set; } = [];
}

internal sealed class SwaggerEndpointAccessAuthorizer(
    OperationalPageAccessEvaluator evaluator,
    IOptions<ModuleSwaggerUIOption> options) : ISwaggerEndpointAccessAuthorizer
{
    public Task<bool> IsAuthorizedAsync(HttpContext httpContext, CancellationToken cancellationToken = default) =>
        evaluator.EvaluateAsync(httpContext.User, options.Value.AuthorizationPolicyOverride, cancellationToken);
}
