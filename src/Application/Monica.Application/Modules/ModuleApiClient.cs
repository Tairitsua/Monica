using Monica.Core.Localization;
using Monica.Core.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.Application.Invocation.Abstractions;
using Monica.Application.Invocation.Models;
using Monica.Application.Invocation.Facades;
using Monica.Application.Invocation.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>Configures explicitly selected API clients and shared HTTP delivery services.</summary>
public static class ModuleApiClientBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers and configures the API client module.
        /// </summary>
        /// <remarks>Use AddApplicationInvocation for typed contracts. Configure an HTTP provider when calls can leave the process.</remarks>
        public ModuleRegistration<ModuleApiClient, ModuleApiClientOption> AddApiClient(
            Action<ModuleApiClientOption>? action = null)
        {
            return builder.AddModule<ModuleApiClient, ModuleApiClientOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleApiClient, ModuleApiClientOption> registration)
    {
        /// <summary>
        /// Selects the provider responsible for named HTTP-client registration.
        /// </summary>
        public ModuleRegistration<ModuleApiClient, ModuleApiClientOption> ConfigHttpClientRegisterProvider<TProvider>()
            where TProvider : class, IApiHttpClientRegisterProvider
        {
            return registration.Configure(options => options.UseHttpClientProvider<TProvider>());
        }

        /// <summary>
        /// Adds HTTP-client customization to every HTTP API registration, including authority providers.
        /// </summary>
        /// <remarks>
        /// Repeated calls append contributions in declaration order. Each contribution runs once per named-client
        /// registration; handlers follow that order, while later assignments to the same client property take precedence.
        /// Use factory-created handlers without capturing request-scoped services in a pooled handler.
        /// </remarks>
        public ModuleRegistration<ModuleApiClient, ModuleApiClientOption> ConfigHttpClientBuilder(
            Action<IHttpClientBuilder> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            return registration.Configure(options => options.CustomHttpClientBuilder += configure);
        }

        /// <summary>Binds provider-error classification to an explicitly selected transport.</summary>
        public ModuleRegistration<ModuleApiClient, ModuleApiClientOption> ConfigResponseClassifier<TClassifier>(string transport)
            where TClassifier : class, IRemoteResponseClassifier
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(transport);
            return registration.Configure(options => options.UseResponseClassifier<TClassifier>(transport));
        }
    }
}

/// <summary>Registers standalone API clients and the Local and HTTP services shared by application invocation.</summary>
public class ModuleApiClient : MonicaModule<ModuleApiClientOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleDependencyInjection>();
        module.Require<ModuleResultEnvelope>();
    }

    public override void ConfigureServices(ModuleContext<ModuleApiClientOption> context)
    {
        var services = context.Services;
        if (Option.CallTimeout <= TimeSpan.Zero || Option.CallTimeout.TotalMilliseconds > uint.MaxValue - 1 ||
            Option.MaxResponseBodyBytes <= 0)
            throw new InvalidOperationException("API timeout and response size must be positive and within supported limits.");
        services.TryAddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddSingleton<Monica.Application.Invocation.Metrics.InvocationMetrics>();
        services.AddSingleton<RemoteResponseDecoder>();
        services.AddSingleton<IRemoteCallClient, RemoteCallFacade>();
        if (Option.ResponseClassifierType is { } classifierType)
            services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IRemoteResponseClassifier), classifierType));
        services.AddHttpContextAccessor();
        services.AddTransient<AuthenticationDelegatingHandler>();
        if (Option.HttpClientRegisterProviderType is { } providerType)
        {
            services.TryAddSingleton(providerType);
        }
    }

}

/// <summary>Configures explicit API client selection and the shared remote call limits.</summary>
public class ModuleApiClientOption : ModuleOptions<ModuleApiClient>
{
    /// <summary>Chooses the provider that configures this module's dedicated HTTP clients.</summary>
    /// <remarks>Provider modules can call this from Describe so transitive and direct registration agree.</remarks>
    public void UseHttpClientProvider<TProvider>() where TProvider : class, IApiHttpClientRegisterProvider =>
        HttpClientRegisterProviderType = typeof(TProvider);

    /// <summary>Binds response classification to an explicit transport. The classifier is registered as a singleton.</summary>
    /// <remarks>The transport must equal the classifier's Transport value; direct HTTP has no classifier by default.</remarks>
    public void UseResponseClassifier<TClassifier>(string transport) where TClassifier : class, IRemoteResponseClassifier
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(transport);
        ProviderTransport = transport;
        ResponseClassifierType = typeof(TClassifier);
    }

    /// <summary>Gets or sets the complete call deadline, including response-body reads. Defaults to 60 seconds.</summary>
    /// <remarks>Borrowed clients retain their own timeout. A shorter client send timeout still takes effect.</remarks>
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets or sets the decoded response limit. Defaults to 16 MiB; increase for known large response contracts.</summary>
    public long MaxResponseBodyBytes { get; set; } = 16 * 1024 * 1024;

    internal string ProviderTransport { get; set; } = "http";
    internal Type? ResponseClassifierType { get; set; }
    /// <summary>
    /// Gets the ordered customization contributions applied to HTTP API registrations.
    /// </summary>
    /// <remarks>ConfigHttpClientBuilder appends contributions; this delegate also configures application authority clients.</remarks>
    public Action<IHttpClientBuilder>? CustomHttpClientBuilder { get; internal set; }

    internal Type? HttpClientRegisterProviderType { get; set; }
}
