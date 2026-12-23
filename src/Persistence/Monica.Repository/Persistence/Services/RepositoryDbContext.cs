using Monica.Locker.EfCore;
using Monica.Core.Execution;
using Monica.EntityFrameworkCore.Extensions;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Extensions;
using Monica.Repository.Persistence.Services.Support;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Services;
using Monica.Repository.Outbox.Models;
using Monica.Repository.Outbox.Services;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.Repository.Inbox.Models;
using Monica.Repository.Inbox.Services;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Monica.Repository.Snapshots.Models;
using Monica.Repository.Snapshots.Services;
using Monica.Repository.Bulk.Services;

namespace Monica.Repository.Persistence.Services;

/// <summary>
/// Base DbContext for Monica repositories. Persistence concepts — audit stamping, soft-delete rewriting,
/// concurrency stamps, and optional durable notification capture — are intrinsic to
/// <see cref="SaveChangesAsync(bool, CancellationToken)"/>. Storage policies apply on every save path;
/// durable notification capture requires a managed UnitOfWork transaction. External delivery runs after commit.
/// </summary>
/// <param name="options">The configured options for this context.</param>
/// <param name="serviceProvider">The application scope that owns this context's collaborators.</param>
public abstract class RepositoryDbContext<TDbContext>(DbContextOptions<TDbContext> options, IServiceProvider serviceProvider)
    : DbContext(options), IRepositoryModelFeatures, IRepositoryContextLifetime, IOutboxStoreContext, IInboxStoreContext
    where TDbContext : DbContext
{
    private IServiceScope? _factoryScope;

    private readonly UnitOfWorkManager? _unitOfWork = serviceProvider.GetService<UnitOfWorkManager>();

    /// <summary>Resolves optional persistence infrastructure from the context's owning scope.</summary>
    /// <remarks>Use constructor injection for repository dependencies. Never dispose this provider.</remarks>
    protected IServiceProvider Services { get; } = serviceProvider;

    private UnitOfWorkManager RequiredUnitOfWork => _unitOfWork
        ?? throw new InvalidOperationException("This operation requires a registered UnitOfWork manager.");

    protected ILogger<RepositoryDbContext<TDbContext>> Logger => Services.GetService<ILogger<RepositoryDbContext<TDbContext>>>() ?? NullLogger<RepositoryDbContext<TDbContext>>.Instance;

    protected ModuleRepositoryOption Options => Services.GetRequiredService<IOptions<ModuleRepositoryOption>>().Value;

    private Exception? _saveFailure;
    private bool _saving;
    Type IRepositoryContextLifetime.RegistrationType => typeof(TDbContext);
    IServiceProvider IRepositoryContextLifetime.Services => Services;
    private readonly List<OutboxMessage> _pendingMessages = [];
    private OutboxDeliverySignal? _localDelivery;
    private OutboxDeliverySignal? _distributedDelivery;
    private RepositoryOutboxOptions? OutboxOptions => Services.GetService<OutboxRegistration<TDbContext>>()?.Options;
    private RepositoryEntityEventOptions? EntityEventOptions => Services.GetService<RepositoryEntityEventOptionsRegistration<TDbContext>>()?.Options;
    bool IRepositoryModelFeatures.HasOutbox => OutboxOptions is not null;
    bool IRepositoryModelFeatures.HasInbox => Services.GetService<InboxRegistration<TDbContext>>() is not null;
    bool IRepositoryModelFeatures.HasInboxRetention => OutboxOptions?.InboxRetention is not null;
    bool IRepositoryModelFeatures.ExcludeOutboxFromMigrations => OutboxOptions?.ExcludeFromMigrations == true;
    bool IRepositoryModelFeatures.ExcludeInboxFromMigrations => Services.GetService<InboxRegistration<TDbContext>>()?.Options.ExcludeFromMigrations == true;
    bool IRepositoryModelFeatures.ExcludeLeasesFromMigrations => OutboxOptions?.LeaseTable.ExcludeFromMigrations == true;
    bool IRepositoryModelFeatures.HasSnapshots => Services.GetService<SnapshotTableRegistration<TDbContext>>() is not null;
    bool IRepositoryModelFeatures.ExcludeSnapshotsFromMigrations => Services.GetService<SnapshotTableRegistration<TDbContext>>()?.ExcludeFromMigrations == true;
    bool IOutboxStoreContext.HasOutbox => OutboxOptions is not null;
    bool IOutboxStoreContext.HasPendingOutboxMessages => _pendingMessages.Count != 0;
    bool IOutboxStoreContext.IsSaving => _saving;
    bool IInboxStoreContext.HasInbox => Services.GetService<InboxRegistration<TDbContext>>() is not null;
    object IRepositoryModelFeatures.ModelCacheKey => ModelCacheKey;

    /// <summary>
    /// Identifies this context's model variant. Override for dynamic mappings such as table shards,
    /// including <c>base.ModelCacheKey</c> and every value that changes the model in the returned key.
    /// Monica adds message-store participation, migration exclusions, and design-time mode automatically.
    /// UseMonicaTableLayout isolates EF's internal model cache by the immutable provider/layout identity.
    /// The getter runs before model initialization and must not access <see cref="DbContext.Model"/>.
    /// </summary>
    protected virtual object ModelCacheKey => GetType();

    /// <summary>
    /// Transfers ownership of the factory-created dependency injection scope to this context.
    /// </summary>
    /// <remarks>
    /// Contexts resolved normally from an application scope never use this path. Factory-created contexts dispose
    /// the attached scope together with the context so scoped dependencies cannot escape their operation boundary.
    /// </remarks>
    internal void OwnFactoryScope(IServiceScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (Interlocked.CompareExchange(ref _factoryScope, scope, null) is not null)
        {
            throw new InvalidOperationException("A repository DbContext can own only one factory scope.");
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        var scope = Interlocked.Exchange(ref _factoryScope, null);
        try
        {
            base.Dispose();
        }
        finally
        {
            scope?.Dispose();
        }
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        var scope = Interlocked.Exchange(ref _factoryScope, null);
        try
        {
            await base.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (scope is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                scope?.Dispose();
            }
        }
    }


    protected readonly DbContextOptions DbContextOptions = options;
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ConfigureRepositoryModel(optionsBuilder);
        optionsBuilder.AddInterceptors(RepositoryOperationInterceptor.Instance);
        var enableSensitiveDataLogging = Options.EnableSensitiveDataLogging
            ?? Services.GetService<IHostEnvironment>()?.IsDevelopment()
            ?? false;

        if (enableSensitiveDataLogging)
        {
            // EF Core must receive this setting during OnConfiguring for parameter values to be included in diagnostics.
            optionsBuilder.EnableSensitiveDataLogging();
        }
    }

    /// <summary>Registers context use and installs repository model variants without changing interception or sensitive logging.</summary>
    /// <remarks>Call this from a custom OnConfiguring policy to retain model identity and pending-change detection.</remarks>
    protected void ConfigureRepositoryModel(DbContextOptionsBuilder optionsBuilder)
    {
        _unitOfWork?.ObserveContext(this);
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, RepositoryModelCacheKeyFactory>();
    }

    #region Model conventions

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HavePrecision(0);
        configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp");
        configurationBuilder.Properties<TimeOnly>().HavePrecision(0);
        configurationBuilder.Properties<TimeSpan>().HavePrecision(0);
        base.ConfigureConventions(configurationBuilder);
    }

    /// <summary>Applies repository identity and conversion conventions. String defaults belong to the owning model.</summary>
    protected virtual void OnModelCreatingExtend(ModelBuilder builder)
    {
        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                // Entity identities belong to the application, including restored pre-existing UUIDs.
                if (typeof(IEntity<Guid>).IsAssignableFrom(entityType.ClrType)
                    && property.Name == nameof(IEntity<Guid>.Id) && property.IsPrimaryKey())
                {
                    builder.Entity(entityType.ClrType).Property(property.Name).ValueGeneratedNever();
                }

                //pgsql will automatically fill in spaces for char type
                if (property.GetColumnType() == "char")
                {
                    property.SetValueConverter(new CharTrimEndValueConverter());
                }

                //Enum conversion database storage as string
                if (property.ClrType.BaseType == typeof(Enum))
                {
                    var columnType = property.GetColumnType();
                    if (columnType == "varchar")
                    {
                        var type = typeof(EnumToStringConverter<>).MakeGenericType(property.ClrType);
                        var converter = Activator.CreateInstance(type, new ConverterMappingHints()) as ValueConverter;
                        property.SetValueConverter(converter);
                    }
                }
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            var type = entityType.ClrType;
            if (entityType.IsOwned() || !typeof(IEntity).IsAssignableFrom(type)) continue;

            var entity = builder.Entity(type);
            entity.UnifiedConfigEntity();
            if (entityType.BaseType is not null || !typeof(IHasSoftDelete).IsAssignableFrom(type)) continue;

            var row = Expression.Parameter(type, "row");
            var deleted = Expression.Call(typeof(EF), nameof(EF.Property), [typeof(bool)],
                row, Expression.Constant(nameof(IHasSoftDelete.IsDeleted)));
            entity.HasQueryFilter(RepositoryQueryFilters.SoftDelete, Expression.Lambda(Expression.Not(deleted), row));
        }

        builder.ApplyEntitySelfConfigurations(Options, Logger);

        builder.ApplyEntitySeparateConfigurations(Options, Logger);

        OnModelCreatingExtend(builder);
        if (Services.GetService<SnapshotTableRegistration<TDbContext>>() is { } snapshotTable)
        {
            var versions = builder.Entity<RepositorySnapshotVersion>();
            versions.ToMonicaInfrastructureTable("MonicaSnapshotVersions", table =>
            {
                if (snapshotTable.ExcludeFromMigrations) table.ExcludeFromMigrations();
            });
            versions.HasKey(x => new { x.SourceId, x.DatasetKey });
            versions.Property(x => x.SourceId).HasMaxLength(200).IsRequired();
            versions.Property(x => x.DatasetKey).HasMaxLength(200).IsRequired();
        }
        if (OutboxOptions is not null)
        {
            builder.ConfigureMonicaLeases(OutboxOptions.LeaseTable);
            var outbox = builder.Entity<OutboxMessage>();
            outbox.ToMonicaInfrastructureTable("MonicaOutbox", table =>
            {
                if (OutboxOptions.ExcludeFromMigrations) table.ExcludeFromMigrations();
            });
            outbox.HasKey(x => x.Sequence);
            outbox.Property(x => x.Sequence).ValueGeneratedOnAdd();
            outbox.HasIndex(x => x.MessageId).IsUnique();
            // Claims seek to the pending range and read in sequence order, even after a long delivered prefix.
            outbox.HasIndex(x => new { x.DeliveredAtUtc, x.Sequence });
            outbox.HasIndex(x => new { x.DeliveryTarget, x.DeliveredAtUtc, x.NextAttemptAtUtc, x.LeaseUntilUtc, x.Sequence });
            outbox.HasIndex(x => new { x.TransportKey, x.OutboxPosition, x.Sequence })
                .HasFilter("\"OutboxPosition\" IS NOT NULL AND \"DeliveredAtUtc\" IS NULL");
            outbox.Property(x => x.MessageId).HasMaxLength(200).IsRequired();
            outbox.Property(x => x.Source).HasMaxLength(200).IsRequired();
            outbox.Property(x => x.EventName).HasMaxLength(200).IsRequired();
            outbox.Property(x => x.TopicName).HasMaxLength(200).IsRequired();
            outbox.Property(x => x.ServiceKey).HasMaxLength(200);
            outbox.Property(x => x.DeliveryTarget).HasMaxLength(66);
            outbox.Property(x => x.TransportKey).HasMaxLength(500);
            outbox.Property(x => x.Body).IsRequired();
            outbox.Property(x => x.LastError).HasMaxLength(1000);
            outbox.Property(x => x.CreatedAtUtc).HasConversion<UtcTimestampValueConverter>();
            outbox.Property(x => x.DeliveredAtUtc).HasConversion<UtcTimestampValueConverter>();
            outbox.Property(x => x.LeaseUntilUtc).HasConversion<UtcTimestampValueConverter>();
            outbox.Property(x => x.NextAttemptAtUtc).HasConversion<UtcTimestampValueConverter>();
        }
        var inboxRegistration = Services.GetService<InboxRegistration<TDbContext>>();
        if (inboxRegistration is not null)
        {
            var inbox = builder.Entity<InboxReceipt>();
            inbox.ToMonicaInfrastructureTable("MonicaInbox", table =>
            {
                if (inboxRegistration.Options.ExcludeFromMigrations) table.ExcludeFromMigrations();
            });
            inbox.HasKey(x => new { x.Consumer, x.Source, x.MessageId });
            if (OutboxOptions?.InboxRetention is not null) inbox.HasIndex(x => x.ReceivedAtUtc);
            inbox.Property(x => x.Consumer).HasMaxLength(200).IsRequired();
            inbox.Property(x => x.Source).HasMaxLength(200).IsRequired();
            inbox.Property(x => x.MessageId).HasMaxLength(200).IsRequired();
            inbox.Property(x => x.ReceivedAtUtc).HasConversion<UtcTimestampValueConverter>();
        }
    }


    #endregion


    /// <summary>
    /// Saves through fixed persistence policies. Outbox snapshots and business rows share the managed UnitOfWork transaction.
    /// No transport is invoked. A read-only root rejects even an empty save before policies or database I/O.
    /// A failure inside the save pipeline faults this context; retry in a fresh scope.
    /// </summary>
    /// <remarks>
    /// SaveChanges(false) is deliberately unsupported: accepting business changes between two internal flushes
    /// is necessary for generated-key outbox capture. Use a transaction and a fresh context when retrying.
    /// Managed saves omit automatic savepoints; a failed save can leave incomplete business/Outbox capture.
    /// Save callbacks must throw when they cannot continue. Their original exception is propagated unchanged.
    /// An explicit abort throws immediately. Caught exceptions do not request rollback, but a failed context
    /// remains unusable; its next save, including the owner's final flush, rejects reuse.
    /// An active operation requires a selected transaction participant, even when no database has joined yet.
    /// Outside an operation, saves retain EF's transaction and savepoint behavior. This method never commits a caller-owned transaction
    /// or starts an additional transaction merely because Outbox is configured.
    /// </remarks>
    public sealed override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        => SaveCoreAsync(true, acceptAllChangesOnSuccess, cancellationToken);

    /// <summary>Synchronous saves apply identical policies and durable capture using synchronous database I/O.</summary>
    public sealed override int SaveChanges(bool acceptAllChangesOnSuccess)
        => SaveCoreAsync(false, acceptAllChangesOnSuccess, CancellationToken.None).GetAwaiter().GetResult();

    void IOutboxStoreContext.StagePreparedMessage(EventMessage message)
    {
        if (_saveFailure is not null) throw new InvalidOperationException("This context's save failed. Retry in a fresh operation scope.", _saveFailure);
        var registration = Services.GetService<OutboxRegistration<TDbContext>>()
            ?? throw new InvalidOperationException("The selected transaction owner must enable AddOutbox.");
        var captured = OutboxMessage.Capture(message, Services.GetService<TimeProvider>() ?? TimeProvider.System);
        if (registration.Options.SharedStoreKey is not null)
            captured.DeliveryTarget = Services.GetRequiredService<OutboxDeliveryCapabilities>().Capture(message);
        _pendingMessages.Add(captured);
        // A flush clears the payloads. Keep one hint per affected loop until the root commits.
        foreach (var signal in registration.Signals)
        {
            if (signal.Scope is not null && signal.Scope != message.Scope) continue;
            if (signal.Scope == EventSubscriptionScope.Distributed) _distributedDelivery = signal;
            else _localDelivery = signal;
            break;
        }
    }

    void IOutboxStoreContext.NotifyCommitted()
    {
        _localDelivery?.Notify();
        _distributedDelivery?.Notify();
    }

    private void ValidateContextState(bool managedTransaction, bool allowSaving = false)
    {
        if (_saveFailure is not null) throw new InvalidOperationException("This context's save failed. Dispose it and retry in a fresh scope.", _saveFailure);
        if (_saving && !allowSaving) throw new InvalidOperationException("Recursive or concurrent saves are not supported.");
        if (!managedTransaction) UnitOfWorkManager.GetValidatedTransactionOwner(this);
    }

    /// <summary>
    /// Validates native database access against this context's save state, operation lifetime,
    /// transaction participation, and physical adapter ownership before provider I/O begins.
    /// </summary>
    /// <remarks>
    /// Provider APIs that bypass EF command interceptors, such as binary COPY, must call this method
    /// immediately before access. It performs no database I/O, starts no transaction, and does not
    /// apply save policies. Callers still own provider-specific prerequisites and failure handling.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The context or operation is failed, terminal, or not a selected participant.</exception>
    /// <exception cref="NotSupportedException">A physical adapter does not share its owner's connection and transaction.</exception>
    public void ValidateDatabaseAccess()
    {
        // Commands within a save still obey the operation lifetime and participant selection.
        var managedTransaction = _unitOfWork?.ValidateParticipantAccess(this) == true;
        ValidateContextState(managedTransaction, allowSaving: true);
    }

    /// <summary>Reports a failed provider operation to the active UnitOfWork in this context's scope.</summary>
    /// <param name="source">The name of the provider operation that failed.</param>
    /// <param name="exception">The original failure.</param>
    /// <remarks>Without an active UnitOfWork this returns to the caller, which must rethrow the original exception.</remarks>
    /// <exception cref="TransactionRollbackOnlyException">The active operation must roll back.</exception>
    public void AbortCurrentUnitOfWork(string source, Exception exception)
        => _unitOfWork?.Current?.Abort(ExecutionTransactionFailure.FromException(source, exception)
            with { DbContextType = GetType().FullName });

    /// <summary>Executes a controlled set-based/native write and declares its complete snapshot dependency effects before I/O.</summary>
    /// <remarks>Call from a named repository method inside an active writable managed UnitOfWork. Declarations are conservative even if no row changes.
    /// This does not synthesize per-entity audit, synchronization or domain events skipped by bulk SQL. The delegate must use this context's transaction.</remarks>
    public async Task<TResult> ExecuteSnapshotWriteAsync<TResult>(IReadOnlyCollection<Type> affectedEntityTypes,
        Func<CancellationToken, Task<TResult>> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(affectedEntityTypes);
        ArgumentNullException.ThrowIfNull(write);
        PrepareNativeWrite(affectedEntityTypes);
        return await write(cancellationToken);
    }

    void IRepositoryContextLifetime.ValidateNativeWriteAccess(bool allowDuringFlushing)
        => ValidateNativeWriteAccess(allowDuringFlushing);

    void IRepositoryContextLifetime.PrepareNativeWrite(IReadOnlyCollection<Type> affectedEntityTypes, bool allowDuringFlushing)
        => PrepareNativeWrite(affectedEntityTypes, allowDuringFlushing);

    private void ValidateNativeWriteAccess(bool allowDuringFlushing)
    {
        RequiredUnitOfWork
            .EnsureWritableTransaction("execute a native write", this, allowDuringFlushing);
        ValidateContextState(managedTransaction: true, allowSaving: true);
    }

    private void PrepareNativeWrite(IReadOnlyCollection<Type> affectedEntityTypes, bool allowDuringFlushing = false)
    {
        ValidateNativeWriteAccess(allowDuringFlushing);
        if (affectedEntityTypes.Count == 0) throw new ArgumentException("Declare at least one affected entity type.", nameof(affectedEntityTypes));
        if (affectedEntityTypes.Any(type => !Model.GetEntityTypes().Any(entity => type.IsAssignableFrom(entity.ClrType))))
            throw new ArgumentException("Every affected entity type must be mapped by this context.", nameof(affectedEntityTypes));
        CaptureSnapshotChanges(affectedEntityTypes);
    }

    private void CaptureSnapshotChanges(IEnumerable<Type> entityTypes)
    {
        if (Services.GetService<SnapshotRegistration<TDbContext>>() is { } registration)
            Services.GetRequiredService<SnapshotTransaction>().Capture(this, registration, entityTypes);
    }

    /// <summary>Checks staged and already-flushed changes affecting a registered dataset in this operation.</summary>
    /// <remarks>Use only to select an explicit application-owned current-state read. This method never merges business state into shared snapshots.</remarks>
    public bool HasUncommittedSnapshotChanges(string datasetKey)
    {
        ValidateDatabaseAccess();
        var registration = Services.GetService<SnapshotRegistration<TDbContext>>()
            ?? throw new InvalidOperationException("This context has no registered snapshot datasets.");
        var dataset = registration.Datasets.SingleOrDefault(x => x.Key == datasetKey)
            ?? throw new ArgumentException("Unknown snapshot dataset.", nameof(datasetKey));
        return Services.GetRequiredService<SnapshotTransaction>().HasChanges(this, registration.SourceId, dataset);
    }

    private async Task<int> SaveCoreAsync(bool useAsync, bool acceptAll, CancellationToken token)
    {
        var managedTransaction = _unitOfWork?.ValidateManagedSave(this) == true;
        ValidateContextState(managedTransaction);
        if (!acceptAll) throw new NotSupportedException("RepositoryDbContext requires acceptAllChangesOnSuccess=true. Retry failures in a fresh scope.");
        _saving = true;
        var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
        var autoSavepoints = Database.AutoSavepointsEnabled;
        try
        {
            token.ThrowIfCancellationRequested();
            // The operation owns recovery across both business and Outbox flushes. A failed context cannot retry.
            if (managedTransaction) Database.AutoSavepointsEnabled = false;
            // Sharding coordinators delegate their EF save to physical RepositoryDbContexts. Policies
            // belong to those actual saves, never to both the aggregate tracker and its physical trackers.
            IReadOnlyList<PersistenceChange> changes = this is IRepositoryContextAdapter { CoordinatesSave: true }
                ? [] : PersistencePolicies.Apply(this, Services, Services.GetServices<IPersistencePolicy>());
            CaptureSnapshotChanges(changes.Select(change => change.Entry.Metadata.ClrType));
            ChangeTracker.AutoDetectChangesEnabled = false;
            var outbox = Services.GetService<OutboxRegistration<TDbContext>>();
            IEntityEventPublishSwitch[] switches = [];
            if (EntityEventOptions is { } entityEvents)
            {
                switches = Services.GetServices<IEntityEventPublishSwitch>().ToArray();
                var projectedChanges = changes.Where(change =>
                    entityEvents.Projections.ContainsKey(change.Entry.Metadata.ClrType)
                    && switches.All(x => x.CanPublish(change.Entry.Entity))).ToArray();
                if (!useAsync && projectedChanges.Any(change =>
                        entityEvents.AsyncEntityTypes.Contains(change.Entry.Metadata.ClrType)))
                    throw new NotSupportedException("An enabled asynchronous entity-event projection requires SaveChangesAsync.");
                if (projectedChanges.Length != 0)
                    RequiredUnitOfWork.RequireOutboxOwner(allowDuringFlushing: true);
            }
            if (outbox is not null && !Database.IsRelational())
                throw new NotSupportedException("Transactional outbox requires a relational provider.");

            var affected = useAsync ? await base.SaveChangesAsync(true, token) : base.SaveChanges(true);
            _unitOfWork?.ThrowIfRollbackOnly("complete saving changes");
            if (useAsync) await CaptureEntityEventsAsync(changes, switches, token);
            else CaptureEntityEvents(changes, switches);
            if (outbox is not null && _pendingMessages.Count != 0)
            {
                outbox.ValidateWriter?.Invoke(this);
                if (outbox.Options.UseBulkInsert)
                {
                    await BulkWriter.ExecuteAsync(this, _pendingMessages, audit: false, useAsync, token, allowDuringFlushing: true);
                }
                else Set<OutboxMessage>().AddRange(_pendingMessages);
            }
            ChangeTracker.DetectChanges();
            if (ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                CaptureSnapshotChanges(ChangeTracker.Entries()
                    .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                    .Select(entry => entry.Metadata.ClrType));
                if (useAsync) await base.SaveChangesAsync(true, token);
                else base.SaveChanges(true);
            }
            _unitOfWork?.ThrowIfRollbackOnly("complete saving changes");
            _pendingMessages.Clear();
            return affected;
        }
        catch (Exception exception)
        {
            _saveFailure = exception;
            throw;
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetect;
            if (managedTransaction) Database.AutoSavepointsEnabled = autoSavepoints;
            _saving = false;
        }
    }

    private async Task CaptureEntityEventsAsync(IReadOnlyList<PersistenceChange> changes,
        IReadOnlyList<IEntityEventPublishSwitch> switches, CancellationToken token)
    {
        var projections = EntityEventOptions?.Projections;
        if (projections is null || changes.Count == 0) return;
        if (!changes.Any(change => projections.ContainsKey(change.Entry.Metadata.ClrType)
                && switches.All(x => x.CanPublish(change.Entry.Entity)))) return;
        var owner = RequiredUnitOfWork.RequireOutboxOwner(allowDuringFlushing: true);
        var factory = Services.GetRequiredService<IEventMessageFactory>();
        foreach (var change in changes)
        {
            if (!projections.TryGetValue(change.Entry.Metadata.ClrType, out var callbacks)
                || switches.Any(x => !x.CanPublish(change.Entry.Entity))) continue;
            foreach (var project in callbacks)
            {
                var payload = project.Async is { } asyncProject
                    ? await asyncProject(Services, change, token)
                    : project.Sync!(Services, change);
                if (payload is not null) StageProjectedEvent(payload, owner, factory);
            }
        }
    }

    private void CaptureEntityEvents(IReadOnlyList<PersistenceChange> changes,
        IReadOnlyList<IEntityEventPublishSwitch> switches)
    {
        var projections = EntityEventOptions?.Projections;
        if (projections is null || changes.Count == 0) return;
        if (!changes.Any(change => projections.ContainsKey(change.Entry.Metadata.ClrType)
                && switches.All(x => x.CanPublish(change.Entry.Entity)))) return;
        var owner = RequiredUnitOfWork.RequireOutboxOwner(allowDuringFlushing: true);
        var factory = Services.GetRequiredService<IEventMessageFactory>();
        foreach (var change in changes)
        {
            if (!projections.TryGetValue(change.Entry.Metadata.ClrType, out var callbacks)
                || switches.Any(x => !x.CanPublish(change.Entry.Entity))) continue;
            foreach (var project in callbacks)
            {
                var payload = project.Sync!(Services, change);
                if (payload is not null) StageProjectedEvent(payload, owner, factory);
            }
        }
    }

    private static void StageProjectedEvent(object payload, IOutboxStoreContext owner, IEventMessageFactory factory)
    {
        var message = factory.Prepare(payload.GetType(), payload, EventSubscriptionScope.Distributed);
        owner.StagePreparedMessage(message);
    }
}
