using Monica.Core.Results;
using Monica.ModelQuery.Models;
using Monica.Repository.Entity.Abstractions;

namespace Monica.Repository.Queries.Abstractions;

/// <summary>Executes model query pages and streams over a caller-owned EF Core query.</summary>
/// <typeparam name="TEntity">The source entity, with a single <c>IEntity&lt;TKey&gt;</c> key.</typeparam>
/// <remarks>
/// Register with <c>AddRepository().AddResourceQueries()</c>. Supply a filtered query from the current DI scope.
/// List options come from the model query request interfaces. The executor applies limits, ordering, and projection.
/// </remarks>
public interface IResourceQueryExecutor<TEntity> where TEntity : class, IEntity
{
    /// <summary>
    /// Counts and pages full rows, ignoring field selection. The reader preserves the window's order and cardinality.
    /// A row implementing <c>IEntityDto&lt;TKey&gt;</c> supplies the cursor. When supplied,
    /// <paramref name="defaultOrder"/> adds leading order terms for requests without explicit sorting.
    /// </summary>
    Task<Page<TRow>> PageAsync<TRow>(IQueryable<TEntity> filtered, object input,
        Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TRow>> readRows,
        CancellationToken cancellationToken = default,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null);

    /// <summary>
    /// Validates optional fields from <c>IFieldSelectionRequest</c> before building the query. With no selection, reads full rows
    /// with their navigation metadata. An empty result with a zero count omits navigation metadata.
    /// With a selection, projects only the requested fields and bypasses the full-row reader.
    /// Set <paramref name="sharded"/> only for providers that omit default ordering on field projections.
    /// </summary>
    Task<Page<object>> PageAsync(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        object input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<object>> readRows,
        CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null);

    /// <summary>
    /// Applies a prepared projection and counts the resulting rows. Distinct requests deduplicate before counting
    /// and use offset paging. Selected pages omit navigation metadata. Set <paramref name="sharded"/> for EF stores
    /// that require skipping default sort during a field projection.
    /// </summary>
    Task<Page<object>> SelectedPageAsync(IQueryable<TEntity> filtered, object input, FieldProjection<TEntity> projection,
        CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null);

    /// <summary>
    /// Validates fields from <c>IFieldSelectionRequest</c> before returning the stream. The query opens on enumeration inside
    /// its repository scope. Streaming honors the maximum row count without a count query or offset.
    /// </summary>
    IAsyncEnumerable<object> StreamAsync(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        object input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<object>> readRows,
        CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null);
}
