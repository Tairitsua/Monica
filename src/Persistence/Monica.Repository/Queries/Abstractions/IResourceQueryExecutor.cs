using Microsoft.EntityFrameworkCore;
using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.Core.Results;
using Monica.ModelQuery.Models;
using Monica.Repository.Entity.Abstractions;

namespace Monica.Repository.Queries.Abstractions;

/// <summary>Defines resource reads over caller-owned, filtered EF Core queries.</summary>
/// <typeparam name="TEntity">The source entity, with a single <c>IEntity&lt;TKey&gt;</c> key.</typeparam>
/// <remarks>
/// Register with <c>AddRepository().AddResourceQueries()</c>. Keep the repository scope alive through enumeration.
/// Factories must apply access restrictions before either the row projection or requested fields are read.
/// </remarks>
public interface IResourceQueryExecutor<TEntity> where TEntity : class, IEntity
{
    /// <summary>Defines a typed read using a queryable projection over an existing filtered source.</summary>
    ResourceQuery<TEntity, TRow> From<TRow>(IQueryable<TEntity> filtered, IHasRequestLimitedResult input,
        Func<IQueryable<TEntity>, IQueryable<TRow>> project, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null) where TRow : class
        => From(_ => Task.FromResult(filtered), input, project, sharded, defaultOrder);

    /// <summary>
    /// Defines a typed read using a queryable projection. Opens the source once per page or stream enumeration.
    /// The projection must preserve the window's order and cardinality.
    /// </summary>
    ResourceQuery<TEntity, TRow> From<TRow>(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        IHasRequestLimitedResult input, Func<IQueryable<TEntity>, IQueryable<TRow>> project,
        bool sharded = false, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null) where TRow : class
        => From(createQuery, input, (window, _) => project(window).AsAsyncEnumerable(), sharded, defaultOrder);

    /// <summary>
    /// Defines a typed read with an asynchronous reader that preserves order and cardinality.
    /// The executor captures paging and ordering options now. The factory and reader run on execution.
    /// Set <paramref name="sharded"/> to omit default key ordering for sharded field projections.
    /// <paramref name="defaultOrder"/> adds leading terms when the request omits sorting.
    /// </summary>
    ResourceQuery<TEntity, TRow> From<TRow>(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        IHasRequestLimitedResult input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TRow>> readRows,
        bool sharded = false, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null) where TRow : class;

    /// <summary>
    /// Applies an already prepared field projection to a filtered source. Selected pages omit navigation metadata.
    /// Distinct requests count unique tuples before offset paging and reject keyset cursors.
    /// </summary>
    Task<Page<object>> SelectedPageAsync(IQueryable<TEntity> filtered, IHasRequestLimitedResult input,
        FieldProjection<TEntity> projection, CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null);
}
