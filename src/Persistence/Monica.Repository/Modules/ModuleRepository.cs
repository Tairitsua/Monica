using System.Data.Common;
using System.Diagnostics.Metrics;
using Monica.Core.Authorization.Models;
using Monica.EventBus.Abstractions;
using Monica.EventBus;
using Monica.Locker.Leases;
using Monica.Repository.Inbox.Annotations;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Inbox.Services;
using Monica.Core.Execution;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Outbox.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.Repository;
using Monica.Repository.Bulk.Abstractions;
using Monica.Repository.Bulk.Services;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Facades;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Metrics;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Services;
using Monica.Repository.Persistence.Services.Support;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Services;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

public static class ModuleRepositoryBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configure the Repository module
        /// </summary>
        public ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddRepository(Action<ModuleRepositoryOption>? action = null)
        {
            return builder.AddModule<ModuleRepository, ModuleRepositoryOption>(action);
        }
    }
}

public class ModuleRepository : MonicaModule<ModuleRepositoryOption>
{
    public override void ConfigureServices(ModuleContext<ModuleRepositoryOption> context)
    {
        var services = context.Services;
        services.TryAddSingleton<IBulkWriter, BulkWriter>();
        services.TryAddSingleton<IRepositoryDbContextRegistry, RepositoryDbContextRegistry>();
        services.TryAddScoped<IRepositoryDbContextDiagnosticsService, RepositoryDbContextDiagnosticsService>();
        services.TryAddScoped<RepositoryDiagnosticsFacade>();
        services.TryAddScoped<EntityEventPublicationScope>();
        services.AddScoped<IEntityEventPublishSwitch>(
            serviceProvider => serviceProvider.GetRequiredService<EntityEventPublicationScope>());

        if (Option.EnableEfCoreConnectionMetrics)
        {
            services.TryAddSingleton<EfCoreConnectionMetrics>();
            services.TryAddSingleton<EfCoreConnectionMetricsInterceptor>();
        }
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleRepositoryOption> discovery)
    {
        discovery.Match(TypeQuery.ClosedClass.ImplementsOpenGeneric(typeof(IRepository<>)), (context, matches) =>
        {
            foreach (var match in matches)
            {
                var type = match.Type;
                if (type.IsGenericType || Application.TypeActivation?.GetActivation(type, TypeActivationKind.Service) == ActivationMode.Disabled)
                    continue;

                context.Registrations.TryAdd(ServiceDescriptor.Scoped(type, type));
                foreach (var contract in match.Shape.Interfaces)
                {
                    // DbContext registration owns the generic stores. Domain contracts can extend either repository shape.
                    if (contract.Assembly != typeof(IRepository<>).Assembly &&
                        match.OpenGenericInterfaces.Any(repository => repository.ClosedInterface.IsAssignableFrom(contract)))
                        context.Registrations.TryAdd(ServiceDescriptor.Scoped(contract, type));
                }
            }
        });
    }

    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(RepositoryPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(RepositoryPermissions.View, PermissionTraits.Sensitive);
                permissions.Write(RepositoryPermissions.Migrate, PermissionTraits.Destructive);
            }, typeof(ModuleRepository)));
        module.Require<ModuleClock>();
        module.Require<ModuleExecutionPipeline, ModuleExecutionPipelineOption>(pipeline =>
            pipeline.AddBehavior(typeof(InboxExecutionBehavior<,>), ExecutionBehaviorOrder.UnitOfWork + 100,
                static descriptor => (descriptor.Point == EventBusExecutionPoints.LocalHandler
                    || descriptor.Point == EventBusExecutionPoints.DistributedHandler
                    || descriptor.Point == EventBusExecutionPoints.DistributedBatchHandler)
                    && (Attribute.IsDefined(descriptor.ComponentType, typeof(InboxAttribute), inherit: true)
                        || descriptor.EntryMethod?.IsDefined(typeof(InboxAttribute), inherit: true) == true)));
    }
}

public static class ModuleRepositoryRegistrationExtensions
{
    /// <summary>
    /// Creates a reusable EF provider configuration for contexts that must share one connection in a DI scope.
    /// Pass the returned delegate to each participating <c>AddDbContext</c> registration on this host.
    /// </summary>
    /// <param name="module">The repository registration for the host.</param>
    /// <param name="factory">Creates a fresh connection on first use in each scope. The scope owns its disposal.</param>
    /// <param name="configure">Configure the same relational provider with the supplied connection, leaving ownership with DI.</param>
    /// <typeparam name="TConnection">The provider's connection type.</typeparam>
    /// <returns>An options callback bound to this declaration's scoped connection.</returns>
    /// <remarks>
    /// Each declaration is independent, even for identical connection strings. Factory-created contexts use
    /// separate scopes. Sharing a connection does not start a transaction or permit concurrent use.
    /// </remarks>
    public static Action<IServiceProvider, DbContextOptionsBuilder> SharedConnection<TConnection>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Func<TConnection> factory,
        Action<DbContextOptionsBuilder, TConnection> configure)
        where TConnection : DbConnection
    {
        var key = new object();
        module.ConfigureServices(context => context.Services.AddKeyedScoped<TConnection>(key, (_, _) => factory()));
        return (services, options) => configure(options, services.GetRequiredKeyedService<TConnection>(key));
    }

    /// <summary>
    /// Registers a scoped repository context using the given EF provider configuration.
    /// The default enables UnitOfWork and selects the domain's sole participating context automatically.
    /// </summary>
    /// <remarks>
    /// Each context created by <see cref="IDbContextFactory{TContext}"/> owns a separate scope.
    /// Use <c>SharedConnection</c> for multiple contexts participating in one physical transaction.
    /// </remarks>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddDbContext<TDbContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Action<DbContextOptionsBuilder> optionsAction,
        DbContextProviderType dbContextProviderType = DbContextProviderType.UnitOfWork)
        where TDbContext : RepositoryDbContext<TDbContext>
        => module.AddDbContext<TDbContext>((_, options) => optionsAction(options), dbContextProviderType);

    /// <summary>
    /// Registers a repository context with access to scoped services while configuring the EF provider.
    /// </summary>
    /// <param name="module">The Repository module registration being configured.</param>
    /// <typeparam name="TDbContext">The repository DbContext type to register.</typeparam>
    /// <param name="optionsAction">Configures the EF Core provider and options for the DbContext.</param>
    /// <param name="dbContextProviderType">
    /// Defaults to <see cref="DbContextProviderType.UnitOfWork"/>. Use <see cref="DbContextProviderType.Default"/> for independently managed stores.
    /// Both modes resolve the same directly registered scoped context.
    /// </param>
    /// <returns>The repository module registration for method chaining.</returns>
    /// <remarks>
    /// The only UnitOfWork context in a declared domain core assembly becomes its automatic transaction context.
    /// With several candidates select a primary via <see cref="ModuleUnitOfWorkOption.ForDomain"/> or select contexts per operation.
    /// Registration also exposes an <see cref="IDbContextFactory{TContext}"/> whose contexts own independent
    /// dependency injection scopes. Factory-created contexts must be disposed by the caller and are safe to create
    /// from long-lived services. This host-owned factory replaces any earlier factory registration for the same
    /// context so the ownership guarantee cannot be bypassed accidentally.
    /// </remarks>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddDbContext<TDbContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Action<IServiceProvider, DbContextOptionsBuilder> optionsAction,
        DbContextProviderType dbContextProviderType = DbContextProviderType.UnitOfWork)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        if (dbContextProviderType == DbContextProviderType.UnitOfWork)
        {
            module.Require<ModuleUnitOfWork>();
        }
        else if (dbContextProviderType != DbContextProviderType.Default)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dbContextProviderType),
                dbContextProviderType,
                "Unknown repository DbContext provider type.");
        }

        module.ConfigureServices(context =>
        {
            context.Services.AddScoped<IDbContextProvider<TDbContext>, DefaultDbContextProvider<TDbContext>>();
            
            context.Services.TryAddSingleton(TimeProvider.System);
            context.Services.AddSingleton(new RepositoryDbContextRegistration(
                typeof(TDbContext),
                dbContextProviderType));
            context.Services.TryAddSingleton(
                typeof(IDbContextOperation<TDbContext>),
                typeof(ScopedDbContextOperation<TDbContext>));
            context.Services.AddDbContext<TDbContext>((serviceProvider, builder) =>
                {
                    builder.UseLoggerFactory(serviceProvider.GetRequiredService<ILoggerFactory>());
                    ConfigureDbContextOptions(context.Options, serviceProvider, builder, optionsAction);
                }, contextLifetime: ServiceLifetime.Scoped, optionsLifetime: ServiceLifetime.Transient);
            context.Services.RemoveAll<IDbContextFactory<TDbContext>>();
            context.Services.AddSingleton<IDbContextFactory<TDbContext>, OwnedScopeDbContextFactory<TDbContext>>();

            context.Services.AddEntityRepositories<TDbContext>();

            context.Services
                .AddTransient<IDbContextDatabaseManager<TDbContext>, DbContextDatabaseManager<TDbContext>>();
        });
        return module;
    }

    /// <summary>
    /// Adds transactional event storage to the selected write context and starts Monica's delivery worker.
    /// Generate an EF migration before deployment. Event names, payload serialization and transport routing
    /// come from the configured EventBus; the primary context in an operation must enable this capability.
    /// </summary>
    /// <remarks>
    /// Register each context once. Its declared domain or role owns delivery; a registration callback cannot
    /// transfer that ownership. Manual or disabled activation holds its worker contribution while retaining
    /// transactional staging and passive dispatch services.
    /// </remarks>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddOutbox<TDbContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Action<RepositoryOutboxOptions>? configure = null)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        var options = new RepositoryOutboxOptions();
        configure?.Invoke(options);
        return RegisterOutboxStorage<TDbContext>(module, options);
    }

    /// <summary>
    /// Declares the physical Outbox and its delivery policy once. Register the repository context separately.
    /// Eligible business writers start the worker; declaring the storage context alone never starts it.
    /// </summary>
    /// <remarks>Use a stable key and a fixed database and table mapping across all writers and replicas.
    /// For PostgreSQL and GaussDB the table must have an explicit schema. Migrations belong to this context.</remarks>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddSharedOutboxStore<TStoreContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module, string storeKey,
        Action<RepositoryOutboxOptions>? configure = null)
        where TStoreContext : RepositoryDbContext<TStoreContext>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeKey);
        var options = new RepositoryOutboxOptions { SharedStoreKey = storeKey, EnableWorker = false };
        configure?.Invoke(options);
        if (options.SharedStoreKey != storeKey || options.EnableWorker)
            throw new ArgumentException("A declared Outbox takes its key from the declaration and its worker admission from its writers.", nameof(configure));
        module.ConfigureServices(context =>
        {
            if (context.Services.Any(d => d.ServiceType == typeof(DeclaredOutboxStore)
                    && d.ImplementationInstance is DeclaredOutboxStore declared && declared.Key == storeKey))
                throw new InvalidOperationException($"Physical Outbox '{storeKey}' has already been declared.");
            context.Services.AddSingleton(new DeclaredOutboxStore(storeKey));
            context.Services.AddSingleton<SharedOutboxBinding<TStoreContext>>();
        });
        return RegisterOutboxStorage<TStoreContext>(module, options);
    }

    /// <summary>
    /// Writes Outbox rows in the business context's own transaction. Explicit and automatic delivery use the
    /// declared store context. The writer's role controls automatic dispatch and quarantine.
    /// </summary>
    /// <param name="module">The repository registration.</param>
    /// <param name="useBulkInsert">Use the writer's registered native bulk provider. The default is EF insertion.</param>
    /// <param name="enableWorker">Allow the writer's role to contribute to the shared worker. Defaults to true.</param>
    /// <remarks>Declare the store with AddSharedOutboxStore in the same host, in either registration order.
    /// Writers exclude the shared tables from migrations and must map the store's database and Outbox table.</remarks>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddOutboxWriter<TDbContext, TStoreContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module, bool useBulkInsert = false, bool enableWorker = true)
        where TDbContext : RepositoryDbContext<TDbContext>
        where TStoreContext : RepositoryDbContext<TStoreContext>
    {
        module.ConfigureServices(context => context.Composition.OnServicesFinalized(services =>
        {
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(SharedOutboxBinding<TStoreContext>)))
                throw new InvalidOperationException($"Outbox writer '{typeof(TDbContext)}' requires a declared shared store '{typeof(TStoreContext)}'.");
        }));
        return RegisterOutboxContext<TDbContext>(module, enableWorker,
            sp => new OutboxRegistration<TDbContext>(sp.GetRequiredService<OutboxRegistration<TStoreContext>>()
                .Options.ForWriter(useBulkInsert, enableWorker))
            {
                ValidateWriter = sp.GetRequiredService<SharedOutboxBinding<TStoreContext>>().ValidateWriter,
                RoleAdmission = sp.GetRequiredService<OutboxRoleAdmission<TDbContext>>()
            }, sp => sp.GetRequiredService<OutboxStorage<TStoreContext>>());
    }

    private static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> RegisterOutboxStorage<TDbContext>(
        ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module, RepositoryOutboxOptions options)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        if (options.SharedStoreKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(options.SharedStoreKey);
            if (options.SharedStoreKey.Length > 200)
                throw new ArgumentOutOfRangeException(nameof(options), "Shared store keys must be at most 200 characters.");
        }
        ArgumentNullException.ThrowIfNull(options.MaintenanceLease);
        options.MaintenanceLease.Validate();
        if (options.DeliveryLease <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Delivery lease must be positive.");
        if (options.PollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Poll interval must be positive.");
        if (options.BatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Batch size must be positive.");
        if (options.DeliveryConcurrency <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Delivery concurrency must be positive.");
        if (options.CleanupBatchSize <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Cleanup batch size must be positive.");
        if (options.CleanupInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Cleanup interval must be positive.");
        if (options.CleanupTimeBudget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Cleanup time budget must be positive.");
        if (options.StatusInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Status interval must be positive.");
        if (options.RetryBaseDelay <= TimeSpan.Zero || options.RetryMaxDelay < options.RetryBaseDelay)
            throw new ArgumentOutOfRangeException(nameof(options), "Retry delays must be positive and ordered.");
        if (options.DeliveredRetention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Delivered retention must be positive.");
        module.ConfigureServices(context => context.Services.AddSingleton(sp => new OutboxStorage<TDbContext>(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<TimeProvider>(), options,
            sp.GetRequiredService<ILogger<OutboxDispatcher<TDbContext>>>(), sp.GetRequiredService<IDbContextFactory<TDbContext>>(),
            options.MaintenanceLeaseStore is { } selection ? sp.GetRequiredKeyedService<IExclusiveLeaseStore>(selection.ServiceKey) : null,
            sp.GetService<IMeterFactory>(), sp.GetService<SharedOutboxBinding<TDbContext>>())));

        return RegisterOutboxContext<TDbContext>(module, options.EnableWorker,
            sp => new OutboxRegistration<TDbContext>(options) { RoleAdmission = sp.GetRequiredService<OutboxRoleAdmission<TDbContext>>() },
            sp => sp.GetRequiredService<OutboxStorage<TDbContext>>());
    }

    private static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> RegisterOutboxContext<TDbContext>(
        ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module, bool enableWorker,
        Func<IServiceProvider, OutboxRegistration<TDbContext>> registration, Func<IServiceProvider, IOutboxStorage> storage)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        module.Require<ModuleUnitOfWork>();
        module.Require<ModuleEventBus>();
        module.Require<ModuleHostedService>();
        module.ConfigureServices(context =>
        {
            if (context.Services.Any(descriptor => descriptor.ServiceType == typeof(OutboxRegistration<TDbContext>)))
                throw new InvalidOperationException($"Outbox context '{typeof(TDbContext).FullName}' must be registered once with one declaring owner.");
            context.Services.AddSingleton<OutboxRoleAdmission<TDbContext>>();
            context.Services.AddSingleton<IRoleLifecycleParticipant>(sp => sp.GetRequiredService<OutboxRoleAdmission<TDbContext>>());
            context.Services.AddSingleton(registration);
            // Inspect the completed host collection at first resolution, including host overrides applied
            // after AddMonica. Never construct scoped transports while building this singleton catalog.
            context.Services.TryAddSingleton(sp => new OutboxDeliveryCapabilities(
                sp.GetRequiredService<IEventSubscriptionRegistry>(),
                context.Services.Where(descriptor => descriptor.ServiceType == typeof(IEventTransport)
                        && (!descriptor.IsKeyedService || descriptor.ServiceKey is string))
                    .Select(descriptor => descriptor.IsKeyedService ? (string?)descriptor.ServiceKey : null)
                    .Distinct().ToArray()));
            context.Services.TryAddScoped<ITransactionalEventSink, TransactionalEventSink>();
            context.Services.AddSingleton(sp => new OutboxDispatcher<TDbContext>(storage(sp),
                sp.GetRequiredService<OutboxRoleAdmission<TDbContext>>()));
            var mode = enableWorker
                ? context.Application.TypeActivation!.GetActivation(typeof(TDbContext), TypeActivationKind.Outbox)
                : ActivationMode.Disabled;
            context.Application.RecordActivation(new ResourceActivation
            {
                Key = $"Outbox:{typeof(TDbContext).FullName}",
                ImplementationType = typeof(TDbContext),
                RegistrationOwner = context.RegistrationOwner,
                Kind = TypeActivationKind.Outbox,
                Mode = mode,
                ModuleType = typeof(ModuleRepository),
                ReasonCode = mode == ActivationMode.Automatic ? ResourceActivationReasonCode.OutboxDispatch : ResourceActivationReasonCode.OutboxStagingOnly,
                Reason = mode == ActivationMode.Automatic ? "Automatic dispatch permitted for this context."
                    : "Background dispatch is held; transactional staging remains available."
            });
            if (mode == ActivationMode.Automatic)
            {
                context.Services.AddSingleton<IOutboxStore>(sp => sp.GetRequiredService<OutboxDispatcher<TDbContext>>());
                context.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OutboxWorker>());
                context.Composition.AdmitHostedLifecycle(
                    context.Services.Last(descriptor => !descriptor.IsKeyedService && descriptor.ImplementationType == typeof(OutboxWorker)), typeof(OutboxWorker));
            }
        });
        return module;
    }

    /// <summary>
    /// Registers side-effect-free entity-to-event projections for the context. Projections run after generated
    /// values exist and stage ordinary Outbox-marked events on the operation's primary transaction context.
    /// Configure <see cref="AddOutbox{TDbContext}"/> on that primary context as well.
    /// </summary>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddEntityEventProjections<TDbContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Action<RepositoryEntityEventOptions> configure)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new RepositoryEntityEventOptions();
        configure(options);
        module.ConfigureServices(context => context.Services.AddSingleton(new RepositoryEntityEventOptionsRegistration<TDbContext>(options)));
        return module;
    }

    /// <summary>
    /// Adds durable Inbox receipts for EventBus handlers marked with <see cref="InboxAttribute"/>.
    /// Their receipt, business changes and outgoing events commit in the selected primary context's transaction.
    /// Generate an EF migration for the MonicaInbox table before deployment.
    /// </summary>
    public static ModuleRegistration<ModuleRepository, ModuleRepositoryOption> AddInbox<TDbContext>(
        this ModuleRegistration<ModuleRepository, ModuleRepositoryOption> module,
        Action<RepositoryInboxOptions>? configure = null)
        where TDbContext : RepositoryDbContext<TDbContext>
    {
        var options = new RepositoryInboxOptions();
        configure?.Invoke(options);
        module.Require<ModuleUnitOfWork>();
        module.Require<ModuleEventBus>();
        module.ConfigureServices(context =>
        {
            context.Services.AddSingleton(new InboxRegistration<TDbContext>(options));
            context.Services.TryAddSingleton(TimeProvider.System);
        });
        return module;
    }

    private static void ConfigureDbContextOptions(
        ModuleRepositoryOption option,
        IServiceProvider serviceProvider,
        DbContextOptionsBuilder builder,
        Action<IServiceProvider, DbContextOptionsBuilder> optionsAction)
    {
        optionsAction(serviceProvider, builder);

        if (option.EnableEfCoreConnectionMetrics)
        {
            builder.AddInterceptors(serviceProvider.GetRequiredService<EfCoreConnectionMetricsInterceptor>());
        }
    }

}

public class ModuleRepositoryOption : ModuleOptions<ModuleRepository>
{
    /// <summary>
    /// Gets or sets whether EF Core includes parameter values in diagnostic output.
    /// </summary>
    /// <remarks>
    /// The default is <see langword="null"/>, which enables sensitive data logging only when the current host's
    /// <see cref="Microsoft.Extensions.Hosting.IHostEnvironment"/> is Development. Set an explicit value when
    /// repository diagnostics must not depend on the host environment.
    /// </remarks>
    public bool? EnableSensitiveDataLogging { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Repository should emit EF Core connection lifecycle metrics.
    /// </summary>
    /// <remarks>
    /// Enable this when a host wants to collect Repository persistence metrics through <c>System.Diagnostics.Metrics</c>
    /// and an OpenTelemetry-compatible exporter. Monica emits the metrics but does not configure any exporter.
    /// </remarks>
    public bool EnableEfCoreConnectionMetrics { get; set; }

    /// <summary>
    /// Disable the entity <see cref="IHasEntitySelfConfig{TEntity}"/> function, which can be turned off when not in use
    /// </summary>
    public bool DisableEntitySelfConfiguration { get; set; }

    /// <summary>
    /// Disables automatic discovery of entity-specific configuration via <see cref="IEntityTypeConfiguration{TEntity}"/>.
    /// You can disable this when automatic registration from <see cref="RepositoryDbContext{TDbContext}"/> is not needed.
    /// </summary>
    public bool DisableEntitySeparateConfiguration { get; set; }

    /// <summary>
    /// Maximum length used for concurrency-stamp columns configured by Repository conventions.
    /// </summary>
    public const int ConcurrencyStampMaxLength = 40;
}

/// <summary>
/// Selects transaction participation; both modes use the directly registered scoped DbContext.
/// </summary>
public enum DbContextProviderType
{
    /// <summary>
    /// Excludes this context from automatic selection. An independent operation can select it explicitly
    /// through UnitOfWorkScopeOptions.DbContextTypes, or own a direct save outside a managed operation.
    /// </summary>
    Default,

    /// <summary>
    /// Uses the current scope's DbContext and enlists it in the operation's transaction.
    /// </summary>
    UnitOfWork
}
