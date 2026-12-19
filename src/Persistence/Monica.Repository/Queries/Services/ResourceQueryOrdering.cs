using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ModelQuery.Abstractions;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Persistence.Extensions;

namespace Monica.Repository.Queries.Services;

/// <summary>Applies the same ordering as resource pages when a query owns its own materialization and pagination.</summary>
/// <typeparam name="TEntity">An entity with one key exposed through <c>IEntity&lt;TKey&gt;</c>.</typeparam>
/// <param name="snapshot">The ModelQuery snapshot used to resolve sorting aliases.</param>
public sealed class ResourceQueryOrdering<TEntity>(IModelQuerySnapshot<TEntity> snapshot) where TEntity : class, IEntity
{
    private static readonly ResourceKey<TEntity> _key = ResourceKey<TEntity>.Instance;

    /// <summary>Applies requested ordering and continues after the optional keyset cursor.</summary>
    /// <param name="query">A filtered EF Core query.</param>
    /// <param name="input">The applicable sorting and paging request interfaces.</param>
    /// <param name="defaultOrder">An optional leading order for requests without explicit sorting.</param>
    /// <param name="skipDefaultKeyOrder">Skips default order terms for sharded field projections without a cursor.</param>
    public IQueryable<TEntity> Apply(IQueryable<TEntity> query, IHasRequestLimitedResult input,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null, bool skipDefaultKeyOrder = false)
    {
        return Apply(query, (input as IHasRequestSorting)?.Sorting, (input as IHasRequestKeysetPage)?.Cursor,
            input is IHasRequestPage { DisablePage: true }, defaultOrder, skipDefaultKeyOrder);
    }

    internal IQueryable<TEntity> Apply(IQueryable<TEntity> query, string? sorting, string? cursor, bool disabled,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder, bool skipDefaultKeyOrder)
    {
        var hasCursor = !string.IsNullOrWhiteSpace(cursor);
        if (sorting is not null)
        {
            var clauses = QueryableSorting.Resolve(sorting, snapshot).ToArray();
            query = QueryableSorting.ApplySorting(query, clauses);
            if (!disabled
                && !clauses.Any(clause => clause.Path.Equals(nameof(IEntity<Guid>.Id), StringComparison.OrdinalIgnoreCase))
                && query.HasBeenOrdered(out var ordered))
                query = _key.ThenByKey(ordered);
        }
        else
        {
            if (defaultOrder is not null) query = defaultOrder(query);
            if (!skipDefaultKeyOrder || hasCursor)
                query = _key.ApplyDefaultSorting(query);
        }

        return hasCursor ? _key.FilterByKeyset(query, cursor!) : query;
    }
}
