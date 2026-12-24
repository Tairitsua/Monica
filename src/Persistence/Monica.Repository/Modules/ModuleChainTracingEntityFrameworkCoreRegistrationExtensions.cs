using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core.Modularity.Abstractions;
using Monica.Repository.ChainTracing.Providers.EntityFrameworkCore;
using Monica.ChainTracing.Services.Support;

namespace Monica.Modules;

/// <summary>Registers EF Core integration for the host's ChainTracing module.</summary>
public static class ModuleChainTracingEntityFrameworkCoreRegistrationExtensions
{
    /// <summary>
    /// In application debug mode, automatically attaches host-owned connection, command, and reader tracing to standard EF Core
    /// DbContext options composition, including factories and pools. An active business chain is required.
    /// Third-party or manually built options use the UseChainTracing options extension. Repeated selection
    /// is idempotent. No connection, transaction, retry, or result-consumption behavior is changed.
    /// </summary>
    public static ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> UseEntityFrameworkCoreTracing(this ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> module)
    {
        module.ConfigureServices(context =>
        {
            if (!context.Application.Application.DebugMode) return;
            context.Services.TryAddSingleton<DatabaseTraceRecorder>();
            context.Services.TryAddSingleton<ChainTracingDbConnectionInterceptor>();
            context.Services.TryAddSingleton<ChainTracingDbCommandInterceptor>();
            context.Services.TryAddEnumerable(ServiceDescriptor.Singleton(
                typeof(IDbContextOptionsConfiguration<>), typeof(ChainTracingDbContextOptionsConfiguration<>)));
        });
        return module;
    }
}
