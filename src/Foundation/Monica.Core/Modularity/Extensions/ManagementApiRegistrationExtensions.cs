using Microsoft.AspNetCore.Http;
using Monica.Core.Modularity.Abstractions;

namespace Monica.Modules;

/// <summary>Explicit management API selection for built-in and application-owned modules.</summary>
public static class ManagementApiRegistrationExtensions
{
    /// <summary>
    /// Maps the module's management routes on an ASP.NET Core host. Disabled by default.
    /// Repeated selections share the first registration's owner and map the routes only once.
    /// Route permissions still apply independently of registration.
    /// </summary>
    public static ModuleRegistration<TModule, TOptions> UseManagementApi<TModule, TOptions>(
        this ModuleRegistration<TModule, TOptions> registration)
        where TModule : MonicaModule<TOptions>, IManagementApiModule, new()
        where TOptions : ModuleOptions<TModule>, new()
    {
        var state = registration.GetMutableRegistration();
        if (state.ManagementApiRegistered)
        {
            return registration;
        }

        var module = (TModule)state.ModuleSingleton;
        registration.RequireWebHost("UseManagementApi() requires an ASP.NET Core host.");
        state.ManagementApiRegistered = true;
        return registration.ConfigureEndpoints(context =>
        {
            var tag = context.Application.ModuleSystem.DefaultApiGroupName ?? typeof(TModule).Name;
            module.UseEndpoints(context, group => module.MapManagementApi(group.WithTags(tag)));
        });
    }
}
