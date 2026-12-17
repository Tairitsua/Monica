using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.WebApi.AutoControllers.Models;
using Monica.WebApi.AutoControllers.Services.Support;
using Monica.WebApi.Crud.Abstractions;
using Monica.WebApi.Crud.Models;
using Monica.WebApi.Crud.Services.Support;
using Monica.WebApi.Crud.Swagger.Services.Support;

namespace Monica.Modules;

/// <summary>Registers the repository-backed MVC adapter.</summary>
public static class ModuleWebApiCrudBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>Enables CRUD discovery, MVC, repositories and EF Core ModelQuery translation without requiring Swagger.</summary>
        /// <remarks>Configure the entity stores separately. The optional CRUD callback runs after the module callback.</remarks>
        public ModuleRegistration<ModuleWebApiCrud, ModuleWebApiCrudOption> AddWebApiCrud(
            Action<ModuleWebApiCrudOption>? configure = null, Action<CrudControllerOption>? configureCrud = null)
            => builder.AddModule<ModuleWebApiCrud, ModuleWebApiCrudOption>(configure)
                .Configure(options => configureCrud?.Invoke(options.Crud));
    }
}

/// <summary>Publishes discovered CRUD services after AutoControllers establishes the MVC application parts.</summary>
public sealed class ModuleWebApiCrud : MonicaModule<ModuleWebApiCrudOption>, IWebHostRequiredModule
{
    private readonly AutoControllerApplicationPartCatalog _controllers = new();

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAutoControllers>();
        module.Require<ModuleRepository>();
        module.Require<ModuleModelQuery>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModuleWebApiCrudOption options, string? profileName)
    {
        var validation = new CrudControllerOptionValidator().Validate(profileName, options.Crud);
        if (validation.Failed)
            throw new OptionsValidationException(nameof(options.Crud), typeof(CrudControllerOption), validation.Failures);
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleWebApiCrudOption> context)
    {
        var services = context.Services;
        services.AddModelQueryEntityFrameworkCore();
        services.AddSingleton<IOptions<CrudControllerOption>>(Options.Create(Option.Crud));
        services.AddSingleton<IOptions<AutoControllerPaginationOption>>(Options.Create(Option.Crud.Pagination));
        services.TryAddSingleton<IConventionalHttpMethodResolver, ConventionalHttpMethodResolver>();
        services.AddTransient<IConventionalRouteBuilder, ConventionalRouteBuilder>();
        services.AddTransient<CrudControllerServiceConvention>();
        services.AddOptions<MvcOptions>().Configure<CrudControllerServiceConvention>(
            (options, convention) => options.Conventions.Add(convention));
        services.AddTransient<IApiDescriptionProvider, CrudApiDescriptionProvider>();
        services.PostConfigureAll<OpenApiOptions>(options => options.AddOperationTransformer<CrudCollectionOperationTransformer>());
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleWebApiCrudOption> discovery)
    {
        discovery.Match(TypeQuery.ClosedClass.AssignableTo<ICrudApplicationService>(), (context, matches) =>
        {
            foreach (var match in matches)
            {
                context.Registrations.TryAdd(ServiceDescriptor.Transient(match.Type, match.Type));
                if (!_controllers.Add(match.Type) ||
                    CrudControllerPrefixMismatch.Create(match.Type, Option.Crud.ServiceNamePrefix) is not { } mismatch)
                    continue;

                Logger.LogWarning(
                    "CRUD controller {ControllerName} ({ControllerType}) uses the full service name because the configured CLR prefix {RequiredPrefix} is missing. Diagnostic source: {DiagnosticSource}.",
                    mismatch.ControllerName, mismatch.ControllerType, mismatch.RequiredPrefix, CrudControllerPrefixMismatch.SOURCE);
            }
        });
    }

    /// <inheritdoc />
    public override void PostConfigureServices(ModuleContext<ModuleWebApiCrudOption> context)
    {
        var mvc = context.Services.AddControllers();
        _controllers.AddTo(mvc);
        mvc.PartManager.FeatureProviders.Add(new CrudControllerFeatureProvider());
    }
}

/// <summary>Controls CRUD publication for one host.</summary>
public sealed class ModuleWebApiCrudOption : ModuleOptions<ModuleWebApiCrud>
{
    /// <summary>Gets the naming, routing, paging and HTTP method conventions used by discovered CRUD services.</summary>
    public CrudControllerOption Crud { get; } = new();
}
