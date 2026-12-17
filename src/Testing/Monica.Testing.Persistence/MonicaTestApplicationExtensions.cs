using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.Repository.Outbox.Services;
using Monica.Repository.Persistence.Services;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Repository.UnitOfWork.Services;
using Monica.Testing.Hosting;

namespace Monica.Testing.Persistence;

/// <summary>Runs database scenarios in independent scopes owned by a started test application.</summary>
public static class MonicaTestApplicationExtensions
{
    /// <summary>
    /// Runs one write operation through the production execution pipeline in a fresh scope.
    /// Requires a registered Repository unit of work. Resolve dependencies inside the callback. Nested shared operations participate in the same transaction.
    /// </summary>
    public static async Task<TResult> ExecuteAsync<TResult>(
        this MonicaTestApplication application,
        Func<MonicaTestScope, Task<TResult>> action,
        UnitOfWorkScopeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await using var scope = application.CreateScope(cancellationToken);
        _ = scope.Resolve<IUnitOfWorkManager>();
        var descriptor = ExecutionDescriptor.ForMethod<ExecutionUnit, TResult>(
            new ExecutionPoint("Monica.Testing.Operation"), typeof(MonicaTestApplication), null,
            isBusinessOperation: true, transactionMode: ExecutionTransactionMode.Automatic);
        var features = new ExecutionFeatureCollection();
        if (options is not null) features.Set(options);
        return await scope.Resolve<IExecutionPipeline>().ExecuteAsync(
            descriptor, ExecutionUnit.Value, null, () => action(scope), cancellationToken, features);
    }

    /// <summary>Runs a write operation without a return value in a fresh production scope.</summary>
    public static Task ExecuteAsync(
        this MonicaTestApplication application,
        Func<MonicaTestScope, Task> action, UnitOfWorkScopeOptions? options = null, CancellationToken cancellationToken = default)
        => application.ExecuteAsync(async scope => { await action(scope); return ExecutionUnit.Value; }, options, cancellationToken);

    /// <summary>
    /// Arranges data in a dedicated context scope. Save explicitly inside the callback before returning IDs or DTOs;
    /// no tracked entity should escape into the act phase. One callback can add an entire heterogeneous graph.
    /// </summary>
    public static async Task<TResult> SeedAsync<TDbContext, TResult>(
        this MonicaTestApplication application,
        Func<TDbContext, CancellationToken, Task<TResult>> seed, CancellationToken cancellationToken = default)
        where TDbContext : DbContext
    {
        await using var scope = application.CreateScope(cancellationToken);
        using var suppressed = scope.Resolve<EntityEventPublicationScope>().Suspend();
        var db = scope.Resolve<TDbContext>();
        var result = await seed(db, cancellationToken);
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Seed callbacks must save their changes before returning.");
        return result;
    }

    /// <summary>Verifies persisted state using a fresh context without saving or starting a write transaction.</summary>
    public static async Task VerifyAsync<TDbContext>(
        this MonicaTestApplication application,
        Func<TDbContext, CancellationToken, Task> verify, CancellationToken cancellationToken = default)
        where TDbContext : DbContext
    {
        await using var scope = application.CreateScope(cancellationToken);
        await verify(scope.Resolve<TDbContext>(), cancellationToken);
    }

    /// <summary>Drains committed outbox rows explicitly, allowing tests to assert capture separately from delivery.</summary>
    public static Task<int> DrainOutboxAsync<TDbContext>(
        this MonicaTestApplication application, int maximumMessages = 100, CancellationToken cancellationToken = default)
        where TDbContext : RepositoryDbContext<TDbContext>
        => application.Services.GetRequiredService<OutboxDispatcher<TDbContext>>().DrainAsync(maximumMessages, cancellationToken);
}
