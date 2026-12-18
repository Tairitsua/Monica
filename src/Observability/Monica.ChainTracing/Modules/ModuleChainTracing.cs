using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.ExceptionHandling.Abstractions;
using Monica.Core.Execution;
using Monica.Core.Execution.Http;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Providers.AspNetCore;
using Monica.ChainTracing.Providers.Execution;
using Monica.ChainTracing.Services;
using Monica.ChainTracing.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleChainTracingBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the ChainTracing module.
        /// </summary>
        public ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> AddChainTracing(Action<ModuleChainTracingOption>? action = null)
        {
            return builder.AddModule<ModuleChainTracing, ModuleChainTracingOption>(action);
        }
    }
}

/// <summary>
/// Chain tracing module.
/// </summary>
public class ModuleChainTracing : MonicaModule<ModuleChainTracingOption>, IWebModule
{
    public override void ConfigureServices(ModuleContext<ModuleChainTracingOption> context)
    {
        var services = context.Services;
        services.AddSingleton<AsyncLocalChainTracingService>();
        services.AddSingleton<IChainTracing>(provider => provider.GetRequiredService<AsyncLocalChainTracingService>());
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleJsonSerialization>();
    }
}

/// <summary>
/// Registration extensions for opt-in chain tracing integrations.
/// </summary>
public static class ModuleChainTracingRegistrationExtensions
{
    /// <summary>
    /// Traces all business operations executed through Monica's execution pipeline, including Task-based
    /// event handlers and jobs. An execution creates and completes its own chain when none is inherited.
    /// Remote attempts are captured at the client boundary even if the caller consumes their results.
    /// This integration does not persist background chains or attach HTTP response metadata.
    /// </summary>
    public static ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> UseExecutionTracing(
        this ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> module)
    {
        module.ConfigureServices(context => context.Services.TryAddSingleton<IRemoteCallTracing, RemoteCallTracing>());
        return module.Require<ModuleExecutionPipeline, ModuleExecutionPipelineOption>(static pipeline =>
            pipeline.AddBehavior(
                typeof(ChainTracingExecutionBehavior<,>),
                ExecutionBehaviorOrder.Diagnostics,
                static descriptor => descriptor.IsBusinessOperation));
    }

    /// <summary>
    /// Traces admitted application HTTP operations from binding through response projection.
    /// Result envelopes carry a public trace identifier. Debug mode also exposes the completed chain
    /// and shared exception diagnostics. Register application endpoints in the Web API module.
    /// </summary>
    public static ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> UseEndpointTracing(
        this ModuleRegistration<ModuleChainTracing, ModuleChainTracingOption> module)
    {
        module.Require<ModuleExceptionHandling>();
        module.ConfigureServices(context =>
        {
            context.Services.TryAddSingleton<ChainResultMetadataAttacher>();
            context.Services.TryAddSingleton<IApplicationEndpointTracing, ApplicationEndpointTracing>();
            context.Services.TryAddSingleton<ExceptionResponseChainDiagnostics>();
            context.Services.TryAddSingleton<IExceptionResponseDiagnostics, ExceptionResponseChainDiagnostics>();
        });
        return module;
    }
}

/// <summary>
/// Configuration options for the chain tracing module.
/// </summary>
public class ModuleChainTracingOption : ModuleOptions<ModuleChainTracing>
{
    /// <summary>
    /// Maximum chain depth to prevent unbounded recursion.
    /// </summary>
    public int MaxChainDepth { get; set; } = 50;

    /// <summary>
    /// Maximum node count to avoid unbounded memory growth.
    /// </summary>
    public int MaxNodeCount { get; set; } = 1000;

    /// <summary>
    /// Service identity of this host. When set, the root node of every chain
    /// carries it, so debug output that aggregates several hosts (a forwarded response) shows which service
    /// recorded each chain. Leave empty for single-process hosts where the origin is obvious.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// Deployed version recorded on each chain root. Supply the host assembly's informational or product
    /// version to retain build and commit metadata, preferably from the same source as service discovery.
    /// Defaults to null, which omits the version. This value is independent of <see cref="ServiceName"/>.
    /// </summary>
    public string? ServiceVersion { get; set; }
}
