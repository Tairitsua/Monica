using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Polly;
using Polly.DependencyInjection;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Provides host composition extensions for registering Monica resilience pipelines backed by
/// <c>Microsoft.Extensions.Resilience</c> and Polly.
/// </summary>
public static class ModuleResilienceBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the resilience module, its <see cref="Polly.Registry.ResiliencePipelineProvider{TKey}"/> registry,
        /// and Microsoft resilience telemetry enrichment.
        /// </summary>
        /// <param name="action">Optional delegate to configure named resilience pipelines.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> AddResilience(
            Action<ModuleResilienceOption>? action = null)
        {
            return builder.AddModule<ModuleResilience, ModuleResilienceOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleResilience, ModuleResilienceOption> registration)
    {
        /// <summary>
        /// Configures or replaces the default untyped resilience pipeline (<see cref="ResiliencePipelineNames.Default"/>).
        /// </summary>
        /// <param name="configure">Delegate configuring the resilience pipeline builder.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> ConfigureDefaultPipeline(
            Action<ResiliencePipelineBuilder> configure)
        {
            return registration.AddResiliencePipeline(ResiliencePipelineNames.Default, configure);
        }

        /// <summary>
        /// Configures or replaces the default untyped resilience pipeline (<see cref="ResiliencePipelineNames.Default"/>)
        /// with access to DI pipeline registration context.
        /// </summary>
        /// <param name="configure">Delegate configuring the resilience pipeline builder with registration context.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> ConfigureDefaultPipeline(
            Action<ResiliencePipelineBuilder, AddResiliencePipelineContext<string>> configure)
        {
            return registration.AddResiliencePipeline(ResiliencePipelineNames.Default, configure);
        }

        /// <summary>
        /// Registers or replaces a named untyped resilience pipeline.
        /// </summary>
        /// <param name="name">Non-empty pipeline key resolved through <see cref="Polly.Registry.ResiliencePipelineProvider{TKey}"/>.</param>
        /// <param name="configure">Delegate configuring the resilience pipeline builder.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> AddResiliencePipeline(
            string name,
            Action<ResiliencePipelineBuilder> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return registration.Configure(options => options.ConfigurePipeline(name, configure));
        }

        /// <summary>
        /// Registers or replaces a named untyped resilience pipeline with access to DI pipeline registration context.
        /// </summary>
        /// <param name="name">Non-empty pipeline key resolved through <see cref="Polly.Registry.ResiliencePipelineProvider{TKey}"/>.</param>
        /// <param name="configure">Delegate configuring the resilience pipeline builder with registration context.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> AddResiliencePipeline(
            string name,
            Action<ResiliencePipelineBuilder, AddResiliencePipelineContext<string>> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return registration.Configure(options => options.ConfigurePipeline(name, configure));
        }

        /// <summary>
        /// Registers or replaces a named typed resilience pipeline for result-based strategies (such as <c>Result</c> or HTTP responses).
        /// </summary>
        /// <typeparam name="TResult">The result type handled by the resilience pipeline.</typeparam>
        /// <param name="name">Non-empty pipeline key resolved through <see cref="Polly.Registry.ResiliencePipelineProvider{TKey}"/>.</param>
        /// <param name="configure">Delegate configuring the typed resilience pipeline builder.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> AddResiliencePipeline<TResult>(
            string name,
            Action<ResiliencePipelineBuilder<TResult>> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return registration.Configure(options => options.ConfigurePipeline(name, configure));
        }

        /// <summary>
        /// Registers or replaces a named typed resilience pipeline with access to DI pipeline registration context.
        /// </summary>
        /// <typeparam name="TResult">The result type handled by the resilience pipeline.</typeparam>
        /// <param name="name">Non-empty pipeline key resolved through <see cref="Polly.Registry.ResiliencePipelineProvider{TKey}"/>.</param>
        /// <param name="configure">Delegate configuring the typed resilience pipeline builder with registration context.</param>
        public ModuleRegistration<ModuleResilience, ModuleResilienceOption> AddResiliencePipeline<TResult>(
            string name,
            Action<ResiliencePipelineBuilder<TResult>, AddResiliencePipelineContext<string>> configure)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(configure);
            return registration.Configure(options => options.ConfigurePipeline(name, configure));
        }
    }
}

/// <summary>
/// Registers Polly resilience pipeline registries, named pipelines, and Microsoft resilience telemetry enrichment.
/// </summary>
public class ModuleResilience : MonicaModule<ModuleResilienceOption>
{
    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleResilienceOption> context)
    {
        context.Services.AddResiliencePipelineRegistry<string>();
        context.Services.AddResilienceEnricher();

        foreach (var registerPipeline in Option.Pipelines.Values)
        {
            registerPipeline(context.Services);
        }
    }
}

/// <summary>
/// Holds named resilience pipeline configurations contributed by framework modules and the host.
/// Later contributions (including host registrations) replace earlier configurations for the same pipeline key and result type.
/// </summary>
public class ModuleResilienceOption : ModuleOptions<ModuleResilience>
{
    internal Dictionary<ResiliencePipelineRegistrationKey, Action<IServiceCollection>> Pipelines { get; } = [];

    /// <summary>
    /// Registers or replaces a named untyped resilience pipeline.
    /// </summary>
    /// <param name="name">Non-empty pipeline key.</param>
    /// <param name="configure">Delegate configuring the resilience pipeline builder.</param>
    /// <returns>The current option instance for chaining.</returns>
    public ModuleResilienceOption ConfigurePipeline(
        string name,
        Action<ResiliencePipelineBuilder> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        Pipelines[new ResiliencePipelineRegistrationKey(null, name)] =
            services => services.AddResiliencePipeline(name, configure);
        return this;
    }

    /// <summary>
    /// Registers or replaces a named untyped resilience pipeline with DI registration context access.
    /// </summary>
    /// <param name="name">Non-empty pipeline key.</param>
    /// <param name="configure">Delegate configuring the resilience pipeline builder with registration context.</param>
    /// <returns>The current option instance for chaining.</returns>
    public ModuleResilienceOption ConfigurePipeline(
        string name,
        Action<ResiliencePipelineBuilder, AddResiliencePipelineContext<string>> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        Pipelines[new ResiliencePipelineRegistrationKey(null, name)] =
            services => services.AddResiliencePipeline(name, configure);
        return this;
    }

    /// <summary>
    /// Registers or replaces a named typed resilience pipeline for result-based handling.
    /// </summary>
    /// <typeparam name="TResult">The result type handled by the resilience pipeline.</typeparam>
    /// <param name="name">Non-empty pipeline key.</param>
    /// <param name="configure">Delegate configuring the typed resilience pipeline builder.</param>
    /// <returns>The current option instance for chaining.</returns>
    public ModuleResilienceOption ConfigurePipeline<TResult>(
        string name,
        Action<ResiliencePipelineBuilder<TResult>> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        Pipelines[new ResiliencePipelineRegistrationKey(typeof(TResult), name)] =
            services => services.AddResiliencePipeline(name, configure);
        return this;
    }

    /// <summary>
    /// Registers or replaces a named typed resilience pipeline with DI registration context access.
    /// </summary>
    /// <typeparam name="TResult">The result type handled by the resilience pipeline.</typeparam>
    /// <param name="name">Non-empty pipeline key.</param>
    /// <param name="configure">Delegate configuring the typed resilience pipeline builder with registration context.</param>
    /// <returns>The current option instance for chaining.</returns>
    public ModuleResilienceOption ConfigurePipeline<TResult>(
        string name,
        Action<ResiliencePipelineBuilder<TResult>, AddResiliencePipelineContext<string>> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        Pipelines[new ResiliencePipelineRegistrationKey(typeof(TResult), name)] =
            services => services.AddResiliencePipeline(name, configure);
        return this;
    }
}

internal readonly record struct ResiliencePipelineRegistrationKey(Type? ResultType, string Name);

/// <summary>
/// Well-known resilience pipeline names owned by <see cref="ModuleResilience"/>.
/// </summary>
public static class ResiliencePipelineNames
{
    /// <summary>
    /// Default general-purpose resilience pipeline name.
    /// </summary>
    public const string Default = "default";
}
