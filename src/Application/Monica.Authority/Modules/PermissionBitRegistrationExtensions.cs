using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Authority.Authorization.Abstractions;
using Monica.Authority.Authorization.Services;
using Monica.Authority.Authorization.Services.Support;
using Monica.Core.Modularity.Abstractions;

namespace Monica.Modules;

/// <summary>Connects enum-backed permission claims to native grant requirements.</summary>
public static class PermissionBitRegistrationExtensions
{
    /// <summary>Registers a bit reader and grant handler. Permission names match enum member names exactly.</summary>
    public static ModuleRegistration<ModuleAuthorization, ModuleAuthorizationOption> AddPermissionBits<TEnum>(
        this ModuleRegistration<ModuleAuthorization, ModuleAuthorizationOption> registration, string claimType)
        where TEnum : struct, Enum
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return registration.ConfigureServices(context =>
        {
            context.Services.AddSingleton<IPermissionBitChecker<TEnum>>(new PermissionBitChecker<TEnum>(claimType));
            context.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PermissionBitGrantHandler<TEnum>>());
        });
    }
}
