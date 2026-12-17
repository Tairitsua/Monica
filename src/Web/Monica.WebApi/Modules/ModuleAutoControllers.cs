using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.WebApi.AutoControllers.Extensions;
using Monica.WebApi.AutoControllers.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleAutoControllersBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers MVC controllers and generated application receivers without repository or CRUD services.
        /// </summary>
        public ModuleRegistration<ModuleAutoControllers, ModuleAutoControllersOption> AddAutoControllers(
            Action<ModuleAutoControllersOption>? configure = null)
        {
            return builder.AddModule<ModuleAutoControllers, ModuleAutoControllersOption>(configure);
        }
    }
}

/// <summary>
/// Discovers host controllers and generated receivers and owns the base MVC application parts.
/// </summary>
public class ModuleAutoControllers : MonicaModule<ModuleAutoControllersOption>, IWebHostRequiredModule
{
    private readonly AutoControllerApplicationPartCatalog _applicationPartCatalog = new();

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleControllers>();
        module.Require<ModuleExceptionHandling>();
    }

    public override void ConfigureServices(ModuleContext<ModuleAutoControllersOption> context)
    {
        var services = context.Services;
        services.AddTransient<IApiDescriptionProvider, RequestEndpointApiDescriptionProvider>();
        services.AddSingleton<ResultEnvelopeMvcFilter>();
        services.AddSingleton<InvalidModelStateMvcFilter>();
        services.AddEndpointsApiExplorer();

        // MVC option configuration is created by DI after the final provider exists, avoiding a temporary container.
        services.AddSingleton<IConfigureOptions<MvcOptions>>(provider =>
            new ConfigureNamedOptions<MvcOptions>(
                Microsoft.Extensions.Options.Options.DefaultName,
                options => options.ConfigAutoController(provider)));
    }

    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleAutoControllersOption> discovery)
    {
        discovery.Match(TypeQuery.ClosedClass.AssignableTo<ControllerBase>(), (context, matches) =>
        {
            foreach (var match in matches)
            {
                context.Registrations.TryAdd(ServiceDescriptor.Transient(match.Type, match.Type));
                _applicationPartCatalog.Add(match.Type);
            }
        });
    }

    public override void PostConfigureServices(ModuleContext<ModuleAutoControllersOption> context)
    {
        var mvcBuilder = context.Services.AddControllers();
        mvcBuilder.PartManager.ApplicationParts.Clear();
        _applicationPartCatalog.AddTo(mvcBuilder);
        mvcBuilder.Services.Replace(
            ServiceDescriptor.Transient<IControllerActivator, ServiceBasedControllerActivator>());
    }

    public override void ConfigureEndpoints(WebModuleContext<ModuleAutoControllersOption> context)
    {
        context.ApplicationBuilder.UseEndpoints(endpoints => endpoints.MapControllers());
    }
}

/// <summary>
/// Configures host controller and application receiver composition.
/// </summary>
public class ModuleAutoControllersOption : ModuleOptions<ModuleAutoControllers>;
