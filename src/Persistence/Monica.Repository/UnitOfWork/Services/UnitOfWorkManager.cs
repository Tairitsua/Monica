using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Storage;
using Monica.Repository.Outbox.Services;
using Monica.Repository.Inbox.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Monica.Core.Execution;
using Monica.Modules;
using Monica.Repository.Persistence.Models;
using Monica.Repository.Persistence.Abstractions;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Repository.Snapshots.Services;

namespace Monica.Repository.UnitOfWork.Services;

/// <summary>Scoped coordinator for one local transaction; never creates or disposes a DbContext scope.</summary>
public sealed class UnitOfWorkManager(
    IServiceProvider services,
    IEnumerable<RepositoryDbContextRegistration> registrations,
    IOptions<ModuleUnitOfWorkOption> configuration) : IUnitOfWorkManager, IUnitOfWork, IExecutionTransaction
{
    private const string ROLLBACK_EXCEPTION_DATA_KEY = "Monica.Repository.UnitOfWork.RollbackException";
    private enum OperationPhase { NotStarted, Starting, Active, Flushing, Finalizing, Terminal }

    private readonly List<DbContext> _contexts = [];
    private List<DbContext>? _contextsBeforeSelection;
    private IDbContextTransaction? _transaction;
    private List<Func<Task>>? _afterCommit;
    private OperationPhase _phase;
    private UnitOfWorkScopeOptions _options = new();
    internal IReadOnlyList<DbContext> ParticipatingContexts => _contexts;

    /// <inheritdoc />
    public IUnitOfWork? Current => _phase is OperationPhase.Active or OperationPhase.Flushing or OperationPhase.Finalizing ? this : null;
    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public bool IsReadOnly => _options.IsReadOnly;

    /// <inheritdoc />
    public bool IsOperationActive
    {
        get { EnsureUsable(); return _phase is not OperationPhase.NotStarted and not OperationPhase.Starting; }
    }

    /// <inheritdoc />
    public bool IsActive => Current is not null && _transaction is not null;

    /// <inheritdoc />
    public ExecutionTransactionFailure? FirstFailure { get; private set; }

    /// <inheritdoc />
    public Task RunAsync(Func<Task> work, UnitOfWorkScopeOptions? options = null, CancellationToken cancellationToken = default)
        => RunAsync(async () => { await work(); return ExecutionUnit.Value; }, options, cancellationToken);

    /// <inheritdoc />
    public async Task<T> RunAsync<T>(Func<Task<T>> work, UnitOfWorkScopeOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        EnsureUsable();
        var execution = services.GetRequiredService<ExecutionScopeContext>();
        using var scope = execution.Enter(services);
        if (_phase != OperationPhase.NotStarted)
        {
            ThrowIfRollbackOnly("execute nested work");
            if (_phase != OperationPhase.Active)
                throw new InvalidOperationException($"Cannot execute nested work during operation phase '{_phase}'.");
            if (_options.IsReadOnly && options?.IsReadOnly != true) EnsureWritableOperation("execute nested writable work");
            if (options is not null) await JoinAsync(options, cancellationToken);
            var nestedResult = await work();
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfRollbackOnly("complete nested work");
            return nestedResult;
        }

        var result = await ExecuteRootAsync(work, options ?? new(), cancellationToken);
        // The physical commit has succeeded. Never mix worker hints into application callback ordering.
        if (_contexts.Count > 0 && _contexts[0] is IOutboxStoreContext owner) owner.NotifyCommitted();
        if (_afterCommit is { } actions)
        {
            _afterCommit = null;
            await RunPostCommitActionsAsync(actions, execution);
        }
        return result;
    }

    private async Task RunPostCommitActionsAsync(List<Func<Task>> actions, ExecutionScopeContext execution)
    {
        var index = 0;
        try
        {
            using var suspended = execution.Suspend();
            for (; index < actions.Count; index++) await actions[index]();
        }
        catch (Exception exception)
        {
            // Suspension has ended. Identify the committed owner even for callbacks registered by a child.
            var failure = new TransactionPostCommitException(Id, index + 1, actions.Count, exception)
            {
                OperationKey = execution.Operation?.OperationKey,
                InvocationId = execution.InvocationId
            };
            services.GetService<ILogger<UnitOfWorkManager>>()?.LogError(failure,
                "Transaction {TransactionId} committed. Callback {CallbackNumber} of {CallbackCount} failed " +
                "for {OperationKey} (invocation {InvocationId}, trace {TraceId}).",
                Id, failure.CallbackNumber, actions.Count, failure.OperationKey, failure.InvocationId, failure.TraceId);
            throw failure;
        }
    }

    /// <inheritdoc />
    public void OnCommitted(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        EnsureWritableTransaction("register a post-commit action");
        (_afterCommit ??= []).Add(action);
    }

    private async Task<T> ExecuteRootAsync<T>(Func<Task<T>> work, UnitOfWorkScopeOptions options, CancellationToken cancellationToken)
    {
        var domainEvents = services.GetRequiredService<DomainEventQueue>();
        Exception? failure = null;
        try
        {
            _phase = OperationPhase.Starting;
            await BeginAsync(options, cancellationToken);
            _phase = OperationPhase.Active;
            var result = await work();
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfRollbackOnly("commit");
            if (!_options.IsReadOnly)
            {
                await domainEvents.DrainAsync(configuration.Value.MaximumDomainEvents, cancellationToken);
                ThrowIfRollbackOnly("flush changes");
                _phase = OperationPhase.Flushing;
                await FlushCoreAsync(cancellationToken);
                _phase = OperationPhase.Finalizing;
                if (services.GetService<SnapshotTransaction>() is { } snapshots)
                    await snapshots.FinalizeAsync(cancellationToken);
            }
            ThrowIfRollbackOnly("commit");
            // No operation callback may change rollback eligibility once physical commit begins.
            _phase = OperationPhase.Terminal;
            if (_transaction is not null) await _transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception operationException)
        {
            failure = operationException;
            _afterCommit = null;
            RecordFailure(ExecutionTransactionFailure.FromException("Execution", operationException));
            try { await RollbackAsync(); }
            catch (Exception rollbackException) { operationException.Data[ROLLBACK_EXCEPTION_DATA_KEY] = rollbackException; }
            throw;
        }
        finally
        {
            _phase = OperationPhase.Terminal;
            domainEvents.Clear();
            if (_transaction is not null)
            {
                try { await _transaction.DisposeAsync(); }
                catch (Exception cleanup)
                {
                    if (failure is not null) failure.Data["Monica.Repository.UnitOfWork.DisposeException"] = cleanup;
                    // Commit/rollback has already established the outcome; a disposal error cannot reverse it.
                    services.GetService<ILogger<UnitOfWorkManager>>()?.LogError(cleanup, "Transaction cleanup failed for operation {OperationId}.", Id);
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
    {
        EnsureWritableOperation("flush changes");
        return await FlushCoreAsync(cancellationToken);
    }

    // A logical root can initialize a context before a nested operation selects a transaction.
    // Observe only contexts actually used, without resolving other stores or forcing EF model creation.
    internal void ObserveContext(DbContext context)
    {
        if (_transaction is null && _phase is OperationPhase.NotStarted or OperationPhase.Active)
            (_contextsBeforeSelection ??= []).Add(context);
    }

    private async Task<int> FlushCoreAsync(CancellationToken cancellationToken)
    {
        if (_contextsBeforeSelection is not null)
        {
            foreach (var context in _contextsBeforeSelection)
            {
                var owner = (context as IRepositoryContextAdapter)?.TransactionOwner ?? context;
                if (!_contexts.Contains(owner) && context.ChangeTracker.HasChanges())
                    throw new InvalidOperationException($"DbContext '{owner.GetType().FullName}' has pending changes but no transaction participant owns them. " +
                        "Select the context with ForDomain or ExecutionTransaction.DbContextTypes before staging writes.");
            }
        }
        var affected = 0;
        foreach (var context in _contexts) affected += await context.SaveChangesAsync(cancellationToken);
        // A later participant can stage a projection on the primary after its first save.
        if (_contexts.Count > 1 && _contexts[0] is IOutboxStoreContext { HasPendingOutboxMessages: true })
            affected += await _contexts[0].SaveChangesAsync(cancellationToken);
        return affected;
    }

    /// <inheritdoc />
    [DoesNotReturn]
    public void Abort(ExecutionTransactionFailure? failure = null)
    {
        EnsureUsable();
        if (Current is null) throw new InvalidOperationException("An active operation is required to abort.");
        RecordFailure(failure ?? new("Explicit", "The caller explicitly requested rollback."));
        throw new TransactionRollbackOnlyException(Id, "continue execution", FirstFailure!);
    }

    private void RecordFailure(ExecutionTransactionFailure failure)
    {
        if (FirstFailure is not null) return;
        var execution = services.GetRequiredService<ExecutionScopeContext>();
        var operation = execution.Operation;
        // A caller naming a different operation must not inherit the parent's invocation identity.
        var inheritOperation = failure.Operation is null;
        var activity = Activity.Current;
        FirstFailure = failure with
        {
            Operation = failure.Operation ?? operation?.DisplayName,
            OperationKey = failure.OperationKey ?? (inheritOperation ? operation?.OperationKey : null),
            InvocationId = failure.InvocationId ?? (inheritOperation ? execution.InvocationId : null),
            TraceId = failure.TraceId ?? activity?.TraceId.ToString(),
            SpanId = failure.SpanId ?? activity?.SpanId.ToString()
        };
        services.GetService<ILogger<UnitOfWorkManager>>()?.LogDebug(FirstFailure.Exception,
            "Transaction {TransactionId} became rollback-only in {Operation} ({FailureSource}): {FailureReason}. " +
            "Status: {ResultStatus}; OperationKey: {OperationKey}; InvocationId: {InvocationId}; TraceId: {TraceId}; " +
            "SpanId: {SpanId}; DbContextType: {DbContextType}; CommandId: {CommandId}.",
            Id, FirstFailure.Operation, FirstFailure.Source, FirstFailure.Reason, FirstFailure.ResultStatus,
            FirstFailure.OperationKey, FirstFailure.InvocationId, FirstFailure.TraceId, FirstFailure.SpanId,
            FirstFailure.DbContextType, FirstFailure.CommandId);
    }

    internal void ThrowIfRollbackOnly(string action)
    {
        EnsureUsable();
        if (FirstFailure is { } failure) throw new TransactionRollbackOnlyException(Id, action, failure);
    }

    internal void EnsureWritableOperation(string action, bool allowDuringFlushing = false)
    {
        ThrowIfRollbackOnly(action);
        if (_phase is OperationPhase.NotStarted or OperationPhase.Starting)
            throw new InvalidOperationException($"Cannot {action}: an active operation is required.");
        if (_options.IsReadOnly)
            throw new InvalidOperationException(
                $"Cannot {action}: operation '{Id}' is a read-only root. " +
                "Use a Command or writable UnitOfWorkScopeOptions, remove the write, or call through WithTransaction(ApiTransaction.Independent).");
        if (_phase != OperationPhase.Active && !(allowDuringFlushing && _phase == OperationPhase.Flushing))
            throw new InvalidOperationException($"Cannot {action} during operation phase '{_phase}'.");
    }

    internal void EnsureWritableTransaction(string action, DbContext? context = null, bool allowDuringFlushing = false)
    {
        EnsureWritableOperation(action, allowDuringFlushing);
        if (_transaction is null || _contexts.Count == 0)
            throw new InvalidOperationException($"Cannot {action}: an active managed transaction is required.");
        if (context is not null) ValidateParticipantAccessCore(context);
    }

    internal IOutboxStoreContext RequireOutboxOwner(bool allowDuringFlushing = false)
    {
        EnsureWritableTransaction("stage an Outbox message", allowDuringFlushing: allowDuringFlushing);
        var primary = _contexts[0];
        if (primary is not IOutboxStoreContext owner || !owner.HasOutbox)
            throw new InvalidOperationException("The primary transaction context must enable AddOutbox.");
        ValidateParticipantAccessCore(primary);
        if (!allowDuringFlushing && owner.IsSaving)
            throw new InvalidOperationException("Cannot stage an Outbox message while the primary transaction context is saving. Publish before saving or use an entity-event projection.");
        return owner;
    }

    internal DbContext RequireInboxOwner()
    {
        EnsureWritableTransaction("handle an Inbox message");
        var primary = _contexts[0];
        if (primary is not IInboxStoreContext { HasInbox: true })
            throw new InvalidOperationException("The primary transaction context must enable AddInbox.");
        ValidateParticipantAccessCore(primary);
        return primary;
    }

    /// <summary>Validates participant access and reports whether the physical transaction is owned by this operation.</summary>
    internal bool ValidateParticipantAccess(DbContext context)
    {
        ThrowIfRollbackOnly("access the database");
        return ValidateParticipantAccessCore(context);
    }

    internal bool ValidateManagedSave(DbContext context)
    {
        if (_phase == OperationPhase.NotStarted) return false;
        EnsureWritableTransaction("save changes", context, allowDuringFlushing: true);
        return true;
    }

    private bool ValidateParticipantAccessCore(DbContext context)
    {
        if (_transaction is null) return false;
        var owner = GetValidatedTransactionOwner(context);
        if (!_contexts.Contains(owner)
            || context.Database.ProviderName != _contexts[0].Database.ProviderName
            || !ReferenceEquals(context.Database.GetDbConnection(), _contexts[0].Database.GetDbConnection())
            || context.Database.CurrentTransaction is not { } current
            || !ReferenceEquals(current.GetDbTransaction(), _transaction.GetDbTransaction()))
        {
            throw new InvalidOperationException($"DbContext '{context.GetType().FullName}' (transaction owner '{owner.GetType().FullName}') " +
                $"must be a selected participant using active transaction '{Id}'. Participants: {string.Join(", ", _contexts.Select(x => x.GetType().FullName))}. " +
                "Select the executing domain's context and share its connection, or call through WithTransaction(ApiTransaction.Independent).");
        }
        return true;
    }

    internal static DbContext GetValidatedTransactionOwner(DbContext context)
    {
        if (context is not IRepositoryContextAdapter { TransactionOwner: { } owner }) return context;
        if (owner.Database.CurrentTransaction is { } transaction
            && (!ReferenceEquals(context.Database.GetDbConnection(), owner.Database.GetDbConnection())
                || context.Database.ProviderName != owner.Database.ProviderName
                || context.Database.CurrentTransaction is not { } physicalTransaction
                || !ReferenceEquals(physicalTransaction.GetDbTransaction(), transaction.GetDbTransaction())))
            throw new NotSupportedException("A physical context must share its logical owner's connection and transaction.");
        return owner;
    }

    private void EnsureUsable()
    {
        if (_phase == OperationPhase.Terminal) throw new InvalidOperationException("This operation scope has ended. Resolve a fresh scope for the next operation.");
    }

    private async Task BeginAsync(UnitOfWorkScopeOptions options, CancellationToken token)
    {
        _options = options;
        token.ThrowIfCancellationRequested();
        var selected = options.DbContextTypes?.Distinct().ToArray()
            ?? registrations.Where(x => x.ProviderType == DbContextProviderType.UnitOfWork)
                .Select(x => x.DbContextType).Distinct().ToArray();
        if (options.DbContextTypes is null && selected.Length > 1)
            throw new InvalidOperationException("Select the operation's DbContext explicitly when multiple write contexts are registered.");
        if (selected.Length > 0) _contextsBeforeSelection = null;
        await EnlistAsync(selected, options, token);
    }

    private async Task JoinAsync(UnitOfWorkScopeOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_transaction is not null && options.IsolationLevel is { } required &&
            required != _transaction.GetDbTransaction().IsolationLevel)
            throw new InvalidOperationException($"Nested isolation '{required}' cannot replace active isolation '{_transaction.GetDbTransaction().IsolationLevel}'.");
        if (options.CommandTimeout is { } timeout && timeout != _options.CommandTimeout)
            throw new InvalidOperationException("Nested work cannot replace the active operation's command timeout.");
        await EnlistAsync(options.DbContextTypes?.Distinct().ToArray() ?? [],
            _options with { IsolationLevel = options.IsolationLevel ?? _options.IsolationLevel }, token);
    }

    private async Task EnlistAsync(IReadOnlyList<Type> selected, UnitOfWorkScopeOptions options, CancellationToken token)
    {
        var additional = new List<DbContext>();
        foreach (var type in selected)
        {
            if (!registrations.Any(registration => registration.DbContextType == type))
                throw new InvalidOperationException($"Context '{type}' is not registered for unit-of-work participation.");
            var context = (DbContext)services.GetRequiredService(type);
            if (_contexts.Contains(context)) continue;
            if (!context.Database.IsRelational()) throw new NotSupportedException("Write operations require a relational provider with real transaction support.");
            if (context.Database.CurrentTransaction is not null)
                throw new InvalidOperationException("The operation boundary must own its transaction; an externally started transaction is already active.");
            additional.Add(context);
        }
        if (additional.Count == 0) return;
        var primary = _contexts.FirstOrDefault() ?? additional[0];
        // Validate all participants before opening a transaction. Independent stores cannot be committed atomically.
        if (additional.Any(x => !ReferenceEquals(x.Database.GetDbConnection(), primary.Database.GetDbConnection())
                               || x.Database.ProviderName != primary.Database.ProviderName))
            throw new NotSupportedException("Shared transactions require the same DbConnection instance and relational provider. " +
                "Reuse one repository.SharedConnection(...) declaration for joint writes. " +
                "Use WithTransaction(ApiTransaction.Independent) only for an independently committed call.");
        foreach (var context in additional)
            if (options.CommandTimeout is { } timeout) context.Database.SetCommandTimeout(timeout);
        if (_transaction is null)
            _transaction = options.IsolationLevel is { } isolation
                ? await primary.Database.BeginTransactionAsync(isolation, token)
                : await primary.Database.BeginTransactionAsync(token);
        foreach (var context in additional)
        {
            if (!ReferenceEquals(context, primary))
                await context.Database.UseTransactionAsync(_transaction.GetDbTransaction(), token);
            _contexts.Add(context);
        }
    }

    private async Task RollbackAsync()
    {
        if (_transaction is not null) await _transaction.RollbackAsync(CancellationToken.None);
    }

}
