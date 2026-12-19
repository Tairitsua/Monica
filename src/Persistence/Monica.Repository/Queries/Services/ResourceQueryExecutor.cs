using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Models;
using Monica.Core.Results;
using Monica.ModelQuery.Abstractions;
using Monica.ModelQuery.Exceptions;
using Monica.ModelQuery.Models;
using Monica.Repository.Entity.Abstractions;
using Monica.Repository.Queries.Abstractions;

namespace Monica.Repository.Queries.Services;

internal sealed class ResourceQueryExecutor<TEntity>(
    IModelQuery<TEntity> modelQuery,
    IModelQuerySnapshot<TEntity> snapshot,
    ResourceQueryOrdering<TEntity> ordering,
    IOptions<ModelQueryPaginationOptions> pagination) : IResourceQueryExecutor<TEntity>
    where TEntity : class, IEntity
{
    private static readonly ResourceKey<TEntity> _key = ResourceKey<TEntity>.Instance;

    private static readonly MethodInfo _readFieldRowsMethod = typeof(ResourceQueryExecutor<TEntity>)
        .GetMethod(nameof(ReadFieldRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    public ResourceQuery<TEntity, TRow> From<TRow>(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        IHasRequestLimitedResult input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TRow>> readRows,
        bool sharded = false, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null) where TRow : class
        => new(this, createQuery, readRows, new(input, pagination.Value, sharded, defaultOrder), input as IFieldSelectionRequest);

    internal FieldProjection<TEntity> CreateProjection(FieldSelection selection) => modelQuery.CreateProjection(selection);

    private IQueryable<TEntity> Order(IQueryable<TEntity> query, ResourceQueryOptions<TEntity> options, bool selected = false)
        => ordering.Apply(query, options.Sorting, options.Cursor, options.Disabled,
            options.DefaultOrder, selected && options.Sharded);

    public Task<Page<object>> SelectedPageAsync(IQueryable<TEntity> filtered, IHasRequestLimitedResult input,
        FieldProjection<TEntity> projection, CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null)
        => ReadSelectedPageAsync(_ => Task.FromResult(filtered), new(input, pagination.Value, sharded, defaultOrder),
            projection, cancellationToken);

    internal async Task<Page<object>> ReadSelectedPageAsync(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        ResourceQueryOptions<TEntity> options, FieldProjection<TEntity> projection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var page = options.GetPageWindow();
        if (options.Distinct && options.HasCursor)
            throw new ModelQueryNormalizationException("Distinct field pages use offset pagination.");

        var filtered = await createQuery(cancellationToken);
        var projected = projection.Apply(options.Distinct ? filtered : Order(filtered, options, selected: true));
        int? total = null;
        if (!options.Distinct && !options.Disabled)
        {
            total = await filtered.CountAsync(cancellationToken);
            if (total == 0) return new Page<object>(0, []);
        }

        var readRows = _readFieldRowsMethod.MakeGenericMethod(projected.ElementType)
            .CreateDelegate<Func<IQueryable, ResourcePageWindow, IEnumerable<SortingClause>?, int?, CancellationToken, Task<Page<object>>>>();
        return await readRows(projected, page, options.Distinct ? GetDistinctSorting(options.Sorting, projection.Fields) : null, total, cancellationToken);
    }

    private static async Task<Page<object>> ReadFieldRowsAsync<TFieldRow>(IQueryable projected, ResourcePageWindow page,
        IEnumerable<SortingClause>? distinctSorting, int? total, CancellationToken ct) where TFieldRow : class
    {
        var query = (IQueryable<TFieldRow>)projected;
        if (distinctSorting is not null)
        {
            var tuples = query.Distinct();
            query = QueryableSorting.ApplySorting(tuples, distinctSorting);
            if (page.Limit is not null) total = await tuples.CountAsync(ct);
        }

        var rows = await page.Apply(query).ToListAsync(ct);
        return new Page<object>(total ?? rows.Count, rows);
    }

    private IEnumerable<SortingClause> GetDistinctSorting(string? sorting, IReadOnlyList<QueryField> fields)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sorting is not null)
        {
            foreach (var clause in QueryableSorting.Resolve(sorting, snapshot, fields))
            {
                if (used.Add(clause.Path)) yield return clause;
            }
        }

        // The complete tuple is unique. Its remaining members break ties before offset paging.
        foreach (var field in fields)
            if (used.Add(field.ReflectionName)) yield return new SortingClause(field.ReflectionName, false);
    }

    internal async Task<Page<TItem>> ReadPageAsync<TItem>(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        ResourceQueryOptions<TEntity> options, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TItem>> readRows,
        CancellationToken cancellationToken) where TItem : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var paging = options.GetPageWindow();
        var filtered = await createQuery(cancellationToken);
        var window = Order(filtered, options);
        int? total = null;
        if (!options.Disabled)
        {
            total = await filtered.CountAsync(cancellationToken);
            if (total == 0) return new Page<TItem>(0, []);
        }

        var rows = await readRows(paging.Apply(window), cancellationToken).ToListAsync(cancellationToken);
        var cursor = rows.Count > 0 ? _key.GetCursor(rows[^1]) : null;
        if (paging is { CurrentPage: { } page, PageSize: { } size })
        {
            var start = (page - 1L) * size + 1;
            for (var index = 0; index < rows.Count; index++)
            {
                if (rows[index] is IHasDtoSequenceNumber numbered)
                    numbered.Num = checked((int)(start + index));
            }
        }

        return new Page<TItem>(total ?? rows.Count, rows, paging.CurrentPage, paging.PageSize, cursor);
    }

    internal async IAsyncEnumerable<TItem> ReadStreamAsync<TItem>(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        ResourceQueryOptions<TEntity> options, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TItem>> readRows,
        bool selected, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filtered = await createQuery(cancellationToken);
        var query = Order(filtered, options, selected).Take(options.Limit);
        await foreach (var row in readRows(query, cancellationToken).WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return row;
        }
    }
}
