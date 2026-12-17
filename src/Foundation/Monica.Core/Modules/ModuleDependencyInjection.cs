using Monica.Core.Authorization.Models;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.DependencyInjection.Facades;
using Monica.Core.DependencyInjection.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleDependencyInjectionBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Adds a scoped resolution cache and permission-checked inspection of the final service collection.
        /// </summary>
        public ModuleRegistration<ModuleDependencyInjection, ModuleDependencyInjectionOption> AddDependencyInjection(Action<ModuleDependencyInjectionOption>? action = null)
        {
            return builder.AddModule<ModuleDependencyInjection, ModuleDependencyInjectionOption>(action);
        }
    }
}

/// <summary>Provides scoped service lookup and native service descriptor diagnostics.</summary>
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
        services.AddScoped<ICachedServiceProvider, CachedServiceProvider>();
        services.AddScoped<DependencyInjectionDiagnosticsFacade>();
        services.AddSingleton(_ => new DependencyInjectionDiagnosticsService(services));
    }
}

/// <summary>Options for scoped service lookup and container diagnostics.</summary>
public class ModuleDependencyInjectionOption : ModuleOptions<ModuleDependencyInjection>;
