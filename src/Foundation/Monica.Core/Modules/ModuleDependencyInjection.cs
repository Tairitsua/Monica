using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.DependencyInjection.Facades;
using Monica.Core.DependencyInjection.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleDependencyInjectionBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Enables permission-checked inspection of the final service collection.
        /// </summary>
        public ModuleRegistration<ModuleDependencyInjection, ModuleDependencyInjectionOption> AddDependencyInjection(Action<ModuleDependencyInjectionOption>? action = null)
        {
            return builder.AddModule<ModuleDependencyInjection, ModuleDependencyInjectionOption>(action);
        }
    }
}

/// <summary>Inspects native service descriptors without activating the registered services.</summary>
public class ModuleDependencyInjection : MonicaModule<ModuleDependencyInjectionOption>
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(DependencyInjectionPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(DependencyInjectionPermissions.View, PermissionTraits.Sensitive);
            }, typeof(ModuleDependencyInjection)));
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleDependencyInjectionOption> context)
    {
        var services = context.Services;
        services.AddScoped<DependencyInjectionDiagnosticsFacade>();
        services.AddSingleton(_ => new DependencyInjectionDiagnosticsService(services));
    }
}

/// <summary>Options for container diagnostics.</summary>
public class ModuleDependencyInjectionOption : ModuleOptions<ModuleDependencyInjection>;
