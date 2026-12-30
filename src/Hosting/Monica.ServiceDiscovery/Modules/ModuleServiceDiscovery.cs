using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.ApplicationModel.Abstractions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.ServiceDiscovery.Abstractions;
using Monica.ServiceDiscovery.Facades;
using Monica.ServiceDiscovery.Localization;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.Providers;
using Monica.ServiceDiscovery.Services;
using Monica.ServiceDiscovery.Services.Support;
using Monica.StateStore.Abstractions;
using Monica.Locker.Leases;
using Polly;
using Polly.Retry;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public class ModuleServiceDiscovery : MonicaModule<ModuleServiceDiscoveryOption>, IManagementApiModule
{
    /// <summary>
    /// Resilience pipeline key for service registration heartbeat retries.
    /// The module registers five retries with exponential backoff and jitter, starting at two seconds.
    /// </summary>
    public const string ResiliencePipelineName = "service-discovery";

    internal const string STATE_STORE_FEATURE = "service-discovery-state-store";

    /// <inheritdoc />
    public override void ValidateOptions(ModuleServiceDiscoveryOption options, string? profileName)
    {
        options.Election.Validate();
        var applicationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var service in options.PredefinedServices)
        {
            if (string.IsNullOrWhiteSpace(service.AppId) || service.AppId != service.AppId.Trim() || !applicationIds.Add(service.AppId))
                throw new InvalidOperationException("Predefined services require unique, nonempty AppIds without surrounding whitespace.");
        }

        if (!Enum.IsDefined(options.Role))
        {
            throw new InvalidOperationException(
                $"Unsupported {nameof(ServiceDiscoveryRole)} value '{options.Role}'.");
        }

        if (options.StorageMode is not { } storageMode)
        {
            throw new InvalidOperationException(
                $"Service discovery storage is not configured. Call {nameof(ModuleServiceDiscoveryBuilderExtensions.UseMemoryStorage)}, " +
                $"{nameof(ModuleServiceDiscoveryBuilderExtensions.UseDistributedStorage)}, or " +
                $"{nameof(ModuleServiceDiscoveryBuilderExtensions.UseExternalKeyedStorage)} when composing the module.");
        }

        if (!Enum.IsDefined(storageMode))
        {
            throw new InvalidOperationException(
                $"Unsupported {nameof(ServiceDiscoveryStorageMode)} value '{storageMode}'.");
        }

        if (storageMode != ServiceDiscoveryStorageMode.Memory && options.LeaderLeaseStore is null)
            throw new InvalidOperationException("Distributed service discovery requires UseLeaderLeaseStore with an explicit keyed lease authority and scope.");

        if (storageMode == ServiceDiscoveryStorageMode.ExternalKeyed)
        {
            if (string.IsNullOrWhiteSpace(options.ExternalStateStoreServiceKey))
            {
                throw new InvalidOperationException(
                    $"{nameof(ModuleServiceDiscoveryOption.ExternalStateStoreServiceKey)} is required when " +
                    $"{nameof(ModuleServiceDiscoveryOption.StorageMode)} is {nameof(ServiceDiscoveryStorageMode.ExternalKeyed)}.");
            }

            return;
        }

        if (options.ExternalStateStoreServiceKey is not null)
        {
            throw new InvalidOperationException(
                $"{nameof(ModuleServiceDiscoveryOption.ExternalStateStoreServiceKey)} can only be configured for " +
                $"{nameof(ServiceDiscoveryStorageMode.ExternalKeyed)} storage.");
        }
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(ServiceDiscoveryPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(ServiceDiscoveryPermissions.View, PermissionTraits.Sensitive);
                permissions.Write(ServiceDiscoveryPermissions.Manage, PermissionTraits.Destructive);
            }, typeof(ModuleServiceDiscovery)));
        module.Require<ModuleDomainCatalog>();
        module.RequireFeature(STATE_STORE_FEATURE);
        module.Require<ModuleLocalization, ModuleLocalizationOption>(
            static localization => localization.AddResource<ServiceDiscoveryResource>());
        module.Require<ModuleHostedService>();
    }

    /// <inheritdoc />
    public override void DeclareContracts(ModuleContractDescriptor<ModuleServiceDiscoveryOption> contracts)
    {
        if (contracts.Options.LeaderLeaseStore is { } leaseSelection)
            contracts.RequireKeyedService<IExclusiveLeaseStore>(leaseSelection.ServiceKey);
        if (Application.TypeActivation is IApplicationModel model)
            ServiceDiscoveryApplicationIdentity.Validate(contracts.Options, model.Deployment);
        switch (contracts.Options.StorageMode)
        {
            case ServiceDiscoveryStorageMode.Memory:
                contracts.RequireService<IMemoryStateStore>();
                break;
            case ServiceDiscoveryStorageMode.Distributed:
                contracts.RequireService<IDistributedStateStore>();
                break;
            case ServiceDiscoveryStorageMode.ExternalKeyed:
                contracts.RequireKeyedService<IStateStore>(
                    contracts.Options.ExternalStateStoreServiceKey
                    ?? throw new InvalidOperationException("External state-store key validation did not run."));
                break;
            default:
                throw new InvalidOperationException("Service discovery storage validation did not run.");
        }
    }

    public override void ConfigureServices(ModuleContext<ModuleServiceDiscoveryOption> context)
    {
        var services = context.Services;
        services.TryAddSingleton(TimeProvider.System);
        services.AddResilienceEnricher();
        services.AddResiliencePipeline(ResiliencePipelineName, static pipeline =>
            pipeline.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 5,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true
            }));

        if (Option.LeaderLeaseStore is { } leaseSelection)
        {
            if (leaseSelection.ServiceKey != nameof(ModuleServiceDiscovery))
                services.AddKeyedSingleton<IExclusiveLeaseStore>(nameof(ModuleServiceDiscovery), (provider, _) =>
                    provider.GetRequiredKeyedService<IExclusiveLeaseStore>(leaseSelection.ServiceKey));
        }
        else
            services.AddKeyedSingleton<IExclusiveLeaseStore>(nameof(ModuleServiceDiscovery), (provider, _) =>
                new InMemoryLeaseStore(provider.GetRequiredService<TimeProvider>()));
        switch (Option.StorageMode)
        {
            case ServiceDiscoveryStorageMode.Memory:
                services.AddKeyedSingleton<IStateStore>(nameof(ModuleServiceDiscovery), (provider, _) =>
                    provider.GetRequiredService<IMemoryStateStore>());
                break;
            case ServiceDiscoveryStorageMode.Distributed:
                services.AddKeyedSingleton<IStateStore>(nameof(ModuleServiceDiscovery), (provider, _) =>
                    provider.GetRequiredService<IDistributedStateStore>());
                break;
            case ServiceDiscoveryStorageMode.ExternalKeyed:
                var externalKey = Option.ExternalStateStoreServiceKey
                    ?? throw new InvalidOperationException("External state-store key validation did not run.");
                if (!string.Equals(externalKey, nameof(ModuleServiceDiscovery), StringComparison.Ordinal))
                {
                    services.AddKeyedSingleton<IStateStore>(nameof(ModuleServiceDiscovery), (provider, _) =>
                        provider.GetRequiredKeyedService<IStateStore>(externalKey));
                }
                break;
            default:
                throw new InvalidOperationException("Service discovery storage validation did not run.");
        }

        if (Option.IncludeListeningAddresses)
        {
            // Register IServerAddressesFeature to retrieve listening addresses.
            services.TryAddSingleton(provider =>
            {
                var server = provider.GetService<IServer>();
                return server?.Features.Get<IServerAddressesFeature>()
                       ?? new ServerAddressesFeature();
            });
        }

        // Register the default IServiceDiscoveryClientInfo implementation.
        // TryAddSingleton allows callers to provide a custom implementation when needed.
        services.TryAddSingleton<IServiceDiscoveryClientInfo, DefaultServiceDiscoveryClientInfo>();
        services.AddScoped<ServiceDiscoveryQueryService>();
        services.AddScoped<ServiceDiscoveryFacade>();
        services.AddSingleton<ReplicaRun>();
        if (Option.EnableReplicaDiagnostics)
        {
            services.AddScoped<ReplicaDiagnosticsFacade>(provider => new ReplicaDiagnosticsFacade(
                provider.GetRequiredService<IPermissionAuthorizer>(), provider.GetRequiredService<IPermissionCatalog>(),
                provider.GetRequiredService<ReplicaRun>(), provider.GetRequiredKeyedService<IStateStore>(nameof(ModuleServiceDiscovery)),
                provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ReplicaDiagnosticsFacade>>()));
            if (Application.Application.AutonomousWork) services.AddSingleton<ReplicaPublisher>();
        }

        // Register the new StateStore foundational services.
        services.TryAddSingleton<IRegistrationStateManager, RegistrationStateManager>();
        services.AddSingleton<LeaderElectionService>();
        services.AddSingleton<ILeaderElectionService>(provider => provider.GetRequiredService<LeaderElectionService>());

        var autonomous = Application.Application.AutonomousWork;
        Application.RecordActivation(new ResourceActivation
        {
            Key = "ServiceDiscovery:registration",
            ImplementationType = typeof(ServiceDiscoveryClientHostedService),
            Kind = TypeActivationKind.HostedService,
            Mode = autonomous ? ActivationMode.Automatic : ActivationMode.Manual,
            ModuleType = typeof(ModuleServiceDiscovery),
            ReasonCode = autonomous ? ResourceActivationReasonCode.DiscoveryRegistryWritable : ResourceActivationReasonCode.DiscoveryRegistryReadOnly,
            Reason = autonomous ? "Registration, heartbeat and election permitted."
                : "Registry queries remain available; registration, heartbeat, election and deletion are held."
        });
        if (autonomous)
        {
            services.AddSingleton<ServiceDiscoveryClientHostedService>();
            services.AddSingleton<IServiceRegistrationCoordinator>(provider =>
                provider.GetRequiredService<ServiceDiscoveryClientHostedService>());
            services.AddHostedService(provider => provider.GetRequiredService<ServiceDiscoveryClientHostedService>());
        }
        else
        {
            services.AddSingleton<IServiceRegistrationCoordinator, HeldServiceRegistrationCoordinator>();
        }

        // Register the default information provider implementation.
        services.TryAddSingleton<IServiceDiscoveryCatalogProvider, DefaultServiceDiscoveryCatalogProvider>();
    }

    /// <inheritdoc />
    public void MapManagementApi(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(ServiceDiscoveryConventions.RegistryLeaderStatus,
            async ([FromServices] ServiceDiscoveryFacade facade) =>
                (await facade.GetRegistryLeaderStatusAsync()).GetResponse())
            .RequirePermission(ServiceDiscoveryPermissions.View)
            .WithName("查询Leader状态")
            .WithSummary("查询 Leader 状态")
            .WithDescription("查询当前实例在服务集群中的 Leader 状态");

        endpoints.MapGet(ServiceDiscoveryConventions.RegistryServiceStatus,
            async ([FromServices] ServiceDiscoveryFacade facade) =>
                (await facade.GetRegistryServiceStatusAsync()).GetResponse())
            .RequirePermission(ServiceDiscoveryPermissions.View)
            .WithName("获取服务状态")
            .WithSummary("获取服务状态")
            .WithDescription("获取当前实例的注册状态和 Leader 信息");
    }
}

public static class ModuleServiceDiscoveryBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the ServiceDiscovery module.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> AddServiceDiscovery(
            Action<ModuleServiceDiscoveryOption>? action = null)
        {
            return builder.AddModule<ModuleServiceDiscovery, ModuleServiceDiscoveryOption>(action);
        }
    }

    extension(ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> registration)
    {
        /// <summary>
        /// Enables passive replica diagnostics in this discovery store. Participating hosts publish a bounded
        /// summary after successful heartbeats. Manual hosts can only read. Last samples expire after 30 minutes.
        /// Registers ObservableInstance for its view permission. No exception retention or probes are enabled.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> UseReplicaDiagnostics()
        {
            registration.Require<ModuleObservableInstance>();
            return registration.Configure(options => options.EnableReplicaDiagnostics = true);
        }

        /// <summary>
        /// Configures this host as a worker. Workers participate in service registration but do not own
        /// application control-plane responsibilities. This is the default role.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> AsWorker()
        {
            return registration.Configure(options => options.Role = ServiceDiscoveryRole.Worker);
        }

        /// <summary>
        /// Configures this host as a registry instance that owns application control-plane responsibilities.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> AsRegistry()
        {
            return registration.Configure(options => options.Role = ServiceDiscoveryRole.Registry);
        }

        /// <summary>
        /// Configures this host as a self-contained registry and worker for single-host deployments.
        /// Storage remains an independent choice and must be selected separately.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> AsStandalone()
        {
            return registration.Configure(options => options.Role = ServiceDiscoveryRole.Standalone);
        }

        /// <summary>
        /// Uses the process-local state store owned by <see cref="ModuleStateStore"/>.
        /// Select this only when service-discovery state does not need to cross process boundaries.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> UseMemoryStorage()
        {
            registration.Require<ModuleStateStore>();
            return registration
                .Configure(options =>
                {
                    options.StorageMode = ServiceDiscoveryStorageMode.Memory;
                    options.ExternalStateStoreServiceKey = null;
                })
                .SatisfyFeature(ModuleServiceDiscovery.STATE_STORE_FEATURE);
        }

        /// <summary>
        /// Uses the distributed provider selected on <see cref="ModuleStateStore"/> and binds it directly to
        /// service discovery without consulting the host's default <see cref="IStateStore"/> registration.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> UseDistributedStorage()
        {
            return registration
                .Require<ModuleStateStore, ModuleStateStoreOption>(static store =>
                    store.RequireFeature(ModuleStateStore.DISTRIBUTED_PROVIDER_FEATURE))
                .Configure(options =>
                {
                    options.StorageMode = ServiceDiscoveryStorageMode.Distributed;
                    options.ExternalStateStoreServiceKey = null;
                })
                .SatisfyFeature(ModuleServiceDiscovery.STATE_STORE_FEATURE);
        }

        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> ConfigureRegistryCatalog<TProvider>()
            where TProvider : class, IServiceDiscoveryCatalogProvider
        {
            return registration.ConfigureServices(context =>
                context.Services.AddSingleton<IServiceDiscoveryCatalogProvider, TProvider>());
        }



        /// <summary>
        /// Uses a keyed state store that the host has registered explicitly. The supplied key is the sole external
        /// provider contract; no unkeyed state-store fallback is consulted.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> UseExternalKeyedStorage(
            string serviceKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(serviceKey);
            return registration
                .Configure(options =>
                {
                    options.StorageMode = ServiceDiscoveryStorageMode.ExternalKeyed;
                    options.ExternalStateStoreServiceKey = serviceKey;
                })
                .SatisfyFeature(ModuleServiceDiscovery.STATE_STORE_FEATURE);
        }

        /// <summary>
        /// Binds leadership and leader observations to a keyed singleton lease authority. Membership remains in the
        /// selected StateStore. Every participant must share this scope and backend; memory storage may omit this
        /// selection for process-local election. Redis users accept possible duplicate leaders during failover.
        /// </summary>
        public ModuleRegistration<ModuleServiceDiscovery, ModuleServiceDiscoveryOption> UseLeaderLeaseStore(
            string serviceKey, string scope) => registration.Configure(options =>
                options.LeaderLeaseStore = new LeaseStoreSelection(serviceKey, scope));
    }
}

public class ModuleServiceDiscoveryOption : ModuleOptions<ModuleServiceDiscovery>
{
    /// <summary>
    /// Explicit keyed authority and namespace for leader election/queries. Required with distributed or external
    /// membership storage. Null uses one process-local lease store only when memory storage is selected.
    /// </summary>
    public LeaseStoreSelection? LeaderLeaseStore { get; set; }
    /// <summary>
    /// Gets the responsibility assigned to this host. The default is <see cref="ServiceDiscoveryRole.Worker"/>.
    /// Use the role registration methods when the host owns registry or standalone control-plane work.
    /// </summary>
    public ServiceDiscoveryRole Role { get; set; } = ServiceDiscoveryRole.Worker;

    /// <summary>
    /// Gets the state-store binding selected for service discovery. There is no implicit default: composition must
    /// select memory, distributed, or an external keyed provider through the registration API.
    /// </summary>
    public ServiceDiscoveryStorageMode? StorageMode { get; internal set; }
   
    /// <summary>
    /// Environment variable keys to read as metadata.
    /// </summary>
    public List<string> MetadataEnvironmentVariables { get; set; } = new();

    /// <summary>
    /// Indicates whether listening addresses should be included as metadata.
    /// </summary>
    public bool IncludeListeningAddresses { get; set; } = true;

    /// <summary>Off by default. Enable on publishers and readers with UseReplicaDiagnostics().</summary>
    public bool EnableReplicaDiagnostics { get; internal set; }
    

    // === Service Identity Configuration ===

    /// <summary>
    /// Subdomain name (optional).
    /// When not configured, ServiceDiscovery uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? DomainName { get; set; }

    /// <summary>
    /// Unique application identifier.
    /// When not configured, ServiceDiscovery uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// With an application model, an explicit value must match its canonical AppId.
    /// </summary>
    public string? AppId { get; set; }

    /// <summary>
    /// Display name of the application.
    /// When not configured, ServiceDiscovery uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// With an application model, the deployment entry owns this value and conflicting overrides fail composition.
    /// </summary>
    public string? AppName { get; set; }

    /// <summary>
    /// Project name.
    /// When not configured, ServiceDiscovery uses the application defaults configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? ProjectName { get; set; }

    // === Version Information ===

    /// <summary>
    /// Application build time stored in UTC.
    /// Defaults to the entry assembly file last write time in UTC.
    /// Local or unspecified configured values are normalized to UTC.
    /// </summary>
    public DateTime? BuildTime { get; set; }

    /// <summary>
    /// Assembly version (defaults to FileVersionInfo).
    /// </summary>
    public string? AssemblyVersion { get; set; }

    /// <summary>
    /// Release version (custom version identifier).
    /// When not configured, ServiceDiscovery uses the application version configured through <see cref="IMonicaBuilder.ConfigureApplication"/>.
    /// </summary>
    public string? ReleaseVersion { get; set; }

    // === Instance Information ===

    /// <summary>
    /// Instance identifier in the format "hostname:processId".
    /// If not set, it is generated automatically as "{COMPUTERNAME/HOSTNAME/MachineName}:{ProcessId}".
    /// </summary>
    public string? FromInstance { get; set; }

    /// <summary>
    /// Expected applications and optional display names, including applications without online registrations.
    /// Defaults to empty. Every application-model deployment entry is included automatically, including empty-role entries.
    /// Names for known deployment applications must agree with their canonical entries; additional external applications are allowed.
    /// </summary>
    public List<PredefinedServiceInfo> PredefinedServices { get; set; } = [];

    /// <summary>
    /// Leader election configuration.
    /// </summary>
    public ElectionConfig Election { get; set; } = new();

    /// <summary>
    /// Gets the host-owned keyed service used when <see cref="StorageMode"/> is
    /// <see cref="ServiceDiscoveryStorageMode.ExternalKeyed"/>. Configure it through
    /// <see cref="ModuleServiceDiscoveryBuilderExtensions.UseExternalKeyedStorage"/>.
    /// </summary>
    public string? ExternalStateStoreServiceKey { get; internal set; }

    #region CoordinatedLeaderService Configuration 
    /// <summary>
    /// Skips waiting for service registration when enabled.
    /// Useful for development and standalone mode. Default: false.
    /// </summary>
    public bool SkipRegistrationWait { get; set; } = false;

    /// <summary>
    /// Maximum time to wait for service registration before starting scheduler services.
    /// Default: 5 minutes.
    /// </summary>
    public TimeSpan RegistrationWaitTimeout { get; set; } = TimeSpan.FromMinutes(5);
    #endregion
}

/// <summary>
/// Defines the application responsibility owned by a service-discovery host.
/// </summary>
public enum ServiceDiscoveryRole
{
    /// <summary>
    /// Participates in service registration and workload execution without owning application control-plane work.
    /// </summary>
    Worker,

    /// <summary>
    /// Owns application control-plane work while participating in distributed service discovery.
    /// </summary>
    Registry,

    /// <summary>
    /// Combines registry and worker responsibilities in a self-contained host.
    /// </summary>
    Standalone
}

/// <summary>
/// Defines how service-discovery state is bound to a concrete store.
/// </summary>
public enum ServiceDiscoveryStorageMode
{
    /// <summary>
    /// Uses the process-local <see cref="IMemoryStateStore"/>.
    /// </summary>
    Memory,

    /// <summary>
    /// Uses the <see cref="IDistributedStateStore"/> selected on the StateStore module.
    /// </summary>
    Distributed,

    /// <summary>
    /// Uses a host-owned keyed <see cref="IStateStore"/> registration.
    /// </summary>
    ExternalKeyed
}
