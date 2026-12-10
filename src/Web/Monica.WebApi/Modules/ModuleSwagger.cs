using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Monica.WebApi.Swagger;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.WebApi.Swagger.Abstractions;
using Monica.WebApi.Swagger.Models;
using Monica.WebApi.Swagger.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>Registers first-party OpenAPI 3.0 documents for the host.</summary>
/// <remarks>
/// Generation uses the HTTP and MVC JSON contract already frozen by ModuleJsonSerialization.
/// The .NET 10 JsonSchemaExporter does not support ReferenceHandler.Preserve; do not enable it
/// in hosts that publish OpenAPI documents.
/// </remarks>
public class ModuleSwagger : MonicaModule<ModuleSwaggerOption>, IWebHostRequiredModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleResultEnvelope>();
    }

    public override void ConfigureServices(ModuleContext<ModuleSwaggerOption> context)
    {
        // Plain generated MVC controllers need a default visibility policy; explicit controller/action settings win.
        context.Services.Configure<MvcOptions>(options => options.Conventions.Add(new ApiExplorerVisibilityConvention()));
        var catalog = new SwaggerDocumentCatalog(Option, Application.Application, Logger,
            Application.TypeActivation as IApplicationModel);
        var documentation = Option.DisableXmlDocumentation ? null : OpenApiXmlDocumentation.Load(
            SwaggerXmlDocumentationFileResolver.Resolve(Option, Logger, Application.TypeFinder),
            !Option.DisableInheritDocFilter, Logger);
        var documents = SwaggerOpenApiConfigurator.RegisterDocuments(context.Services, Option, catalog, documentation);
        var names = Array.AsReadOnly(documents.Select(document => document.Name).ToArray());
        context.Services.AddSingleton<ISwaggerDocumentProvider>(services => new SwaggerDocumentProvider(services, names));
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleSwaggerOption> context) =>
        context.ApplicationBuilder.UseEndpoints(endpoints =>
            endpoints.MapOpenApi(SwaggerRoutes.DEFAULT_ROUTE + "/{documentName}/swagger.json")
                .AddEndpointFilter(async (invocation, next) =>
                {
                    var http = invocation.HttpContext;
                    var cancellationToken = http.RequestAborted;
                    if (!await IsDocumentAuthorizedAsync(http, cancellationToken))
                        return Results.StatusCode(http.User.Identity?.IsAuthenticated == true
                            ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized);
                    return await next(invocation);
                }));

    private async Task<bool> IsDocumentAuthorizedAsync(HttpContext http, CancellationToken cancellationToken)
    {
        try
        {
            var services = http.RequestServices;
            if (!string.IsNullOrWhiteSpace(Option.AuthorizationPolicy))
            {
                var provider = services.GetService<IAuthorizationPolicyProvider>();
                var authorization = services.GetService<IAuthorizationService>();
                if (provider is null || authorization is null ||
                    await provider.GetPolicyAsync(Option.AuthorizationPolicy) is not { } policy ||
                    !(await authorization.AuthorizeAsync(http.User, null, policy.Requirements)).Succeeded)
                    return false;
            }

            foreach (var authorizer in services.GetServices<ISwaggerEndpointAccessAuthorizer>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!await authorizer.IsAuthorizedAsync(http, cancellationToken))
                    return false;
            }
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private sealed class ApiExplorerVisibilityConvention : IApplicationModelConvention
    {
        public void Apply(Microsoft.AspNetCore.Mvc.ApplicationModels.ApplicationModel application) =>
            application.ApiExplorer.IsVisible ??= true;
    }
}

public static class ModuleSwaggerBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers headless OpenAPI document generation. An application model adds one role.{roleId} document for each
        /// selected locally available role; mapped operations alone populate those documents.
        /// </summary>
        public ModuleRegistration<ModuleSwagger, ModuleSwaggerOption> AddSwagger(
            Action<ModuleSwaggerOption>? action = null)
        {
            return builder.AddModule<ModuleSwagger, ModuleSwaggerOption>(action);
        }
    }
}

public class ModuleSwaggerOption : ModuleOptions<ModuleSwagger>
{
    /// <summary>
    /// Callback that can extend Swagger generation after Monica's document defaults have been applied.
    /// </summary>
    /// <remarks>A custom inclusion predicate can exclude operations from native documents, but native document routing still applies. Documents registered directly by this callback retain its predicate.</remarks>
    public Action<SwaggerOpenApiGenerationBuilder>? ExtendOpenApiAction { get; set; }

    /// <summary>
    /// Optional host authorization policy for raw OpenAPI document requests. Null leaves the headless endpoint open
    /// unless an endpoint access authorizer is registered. All configured policies must allow access.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    /// <summary>
    /// Application name used by the default business document title.
    /// When not configured, Swagger uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? AppName { get; set; }

    /// <summary>
    /// OpenAPI version stamped onto every registered Swagger document. Defaults to <c>v1</c>.
    /// This API version is intentionally independent from application release or display versions.
    /// </summary>
    public string? ApiVersion { get; set; }

    /// <summary>
    /// Route segment of the primary business document. When not set, the Swagger module falls back to <see cref="ApiVersion"/>.
    /// </summary>
    public string? BusinessDocumentName { get; set; }

    /// <summary>
    /// Display title of the primary business document. When not set, the Swagger module uses the resolved application name.
    /// </summary>
    public string? BusinessDocumentTitle { get; set; }

    /// <summary>
    /// Top-level OpenAPI description of the primary business document.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Monica framework document settings. Set <see cref="MonicaDocumentSettings.Enabled"/> to <see langword="false"/> to suppress it entirely.
    /// </summary>
    public MonicaDocumentSettings Monica { get; set; } = new();

    /// <summary>
    /// Additional Swagger documents registered beyond the primary business, Monica framework and selected-role documents.
    /// Names must be unique across all these documents, ignoring case.
    /// </summary>
    public IList<SwaggerDocumentDescriptor> AdditionalDocuments { get; } = new List<SwaggerDocumentDescriptor>();

    /// <summary>
    /// Optional endpoint-to-document override. Return a registered document name to force the document, or <see langword="null"/> to fall through to the default resolution chain.
    /// </summary>
    /// <remarks>Recognized API Explorer groups follow this override, then framework ownership, compiled operation or controller role ownership, and the default business document.</remarks>
    public Func<ApiDescription, string?>? DocumentNameResolver { get; set; }

    /// <summary>
    /// Disable Swagger's automatic XML documentation loading.
    /// </summary>
    public bool DisableXmlDocumentation { get; set; }

    /// <summary>
    /// Names of the service projects whose XML documentation should be picked up for Swagger; each project must set `<GenerateDocumentationFile>True</GenerateDocumentationFile>`.
    /// </summary>
    public string[]? DocumentAssemblies { get; set; }

    /// <summary>
    /// Disable automatically adding module-system-related assemblies to the Swagger generation pipeline.
    /// </summary>
    public bool DisableAutoIncludeModuleSystemRelatedAsDocumentAssembly { get; set; }

    /// <summary>
    /// Adds JWT Bearer security metadata to generated OpenAPI documents. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// This option describes bearer credentials for documented operations. It does not enforce an authorization policy
    /// on the Swagger UI, document endpoints, or application operations; configure their access policy separately.
    /// </remarks>
    public bool UseAuth { get; set; }

    /// <summary>
    /// Disable the inheritdoc filter that imports XML comments from referenced methods.
    /// </summary>
    public bool DisableInheritDocFilter { get; set; }

}
