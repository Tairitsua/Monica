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

    private FieldProjection<TEntity>? GetProjection(object input)
        => input is IFieldSelectionRequest request && request.GetFieldSelection() is { } selection
            ? modelQuery.CreateProjection(selection) : null;

    public async Task<Page<object>> PageAsync(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        object input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<object>> readRows,
        CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var projection = GetProjection(input);
        var filtered = await createQuery(cancellationToken);
        if (projection is not null)
            return await SelectedPageAsync(filtered, input, projection, cancellationToken, sharded, defaultOrder);

        var page = await PageAsync(filtered, input, readRows, cancellationToken, defaultOrder);
        return page.TotalCount == 0 && page.PageSize is not null ? new Page<object>(0, []) : page;
    }

    public async Task<Page<object>> SelectedPageAsync(IQueryable<TEntity> filtered, object input,
        FieldProjection<TEntity> projection, CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var page = GetPagingWindow(input);
        var distinct = (input as IHasRequestFeature)?.GetSetting()?.FeatureFlags?.HasFlag(ERequestFeature.Distinct) is true;
        if (distinct && input is IHasRequestKeysetPage cursor && cursor.HasUsingKeyset())
            throw new ModelQueryNormalizationException("Distinct field pages use offset pagination.");

        var projected = projection.Apply(distinct ? filtered : ordering.Apply(filtered, input, defaultOrder, sharded));
        int? total = null;
        if (!distinct && input is not IHasRequestPage { DisablePage: true })
        {
            total = await filtered.CountAsync(cancellationToken);
            if (total == 0) return new Page<object>(0, []);
        }

        var readRows = _readFieldRowsMethod.MakeGenericMethod(projected.ElementType)
            .CreateDelegate<Func<IQueryable, PageWindow, IEnumerable<SortingClause>?, int?, CancellationToken, Task<Page<object>>>>();
        return await readRows(projected, page, distinct ? GetDistinctSorting(input, projection.Fields) : null, total, cancellationToken);
    }

    private static async Task<Page<object>> ReadFieldRowsAsync<TFieldRow>(IQueryable projected, PageWindow page,
        IEnumerable<SortingClause>? distinctSorting, int? total, CancellationToken ct) where TFieldRow : class
    {
        var query = (IQueryable<TFieldRow>)projected;
        if (distinctSorting is not null)
        {
            var tuples = query.Distinct();
            query = QueryableSorting.ApplySorting(tuples, distinctSorting);
            total = await tuples.CountAsync(ct);
        }

        var rows = await page.Apply(query).ToListAsync(ct);
        return new Page<object>(total ?? rows.Count, rows);
    }

    private IEnumerable<SortingClause> ResolveSorting(string sorting, IReadOnlyList<QueryField>? distinctFields = null)
        => QueryableSorting.Resolve(sorting, snapshot, distinctFields);

    private IEnumerable<SortingClause> GetDistinctSorting(object input, IReadOnlyList<QueryField> fields)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (input is IHasRequestSorting { Sorting: { } sorting })
        {
            foreach (var clause in ResolveSorting(sorting, fields))
            {
                if (used.Add(clause.Path)) yield return clause;
            }
        }

        // The complete tuple is unique. Its remaining members break ties before offset paging.
        foreach (var field in fields)
            if (used.Add(field.ReflectionName)) yield return new SortingClause(field.ReflectionName, false);
    }

    public async Task<Page<TItem>> PageAsync<TItem>(IQueryable<TEntity> filtered, object input,
        Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<TItem>> readRows,
        CancellationToken cancellationToken = default, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var paging = GetPagingWindow(input);
        var window = ordering.Apply(filtered, input, defaultOrder);
        int? total = null;
        if (input is not IHasRequestPage { DisablePage: true } && !ShouldSkipEntityCount(input))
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
                {
                    numbered.Num = checked((int)(start + index));
                    rows[index] = (TItem)numbered;
                }
            }
        }

        return new Page<TItem>(total ?? rows.Count, rows, paging.CurrentPage, paging.PageSize, cursor);
    }

    public IAsyncEnumerable<object> StreamAsync(Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery,
        object input, Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<object>> readRows,
        CancellationToken cancellationToken = default, bool sharded = false,
        Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder = null)
        => ReadStreamAsync(createQuery, input, readRows, GetProjection(input), sharded, defaultOrder, cancellationToken);

    private async IAsyncEnumerable<object> ReadStreamAsync(
        Func<CancellationToken, Task<IQueryable<TEntity>>> createQuery, object input,
        Func<IQueryable<TEntity>, CancellationToken, IAsyncEnumerable<object>> readRows, FieldProjection<TEntity>? projection,
        bool sharded, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyHostPagingDefaults(input);
        var filtered = await createQuery(cancellationToken);
        var query = ordering.Apply(filtered, input, defaultOrder, projection is not null && sharded);
        if (input is IHasRequestLimitedResult limited) query = query.Take(limited.MaxResultCount);

        var rows = projection is null
            ? readRows(query, cancellationToken)
            : (IAsyncEnumerable<object>)projection.Apply(query);
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return row;
        }
    }

    private readonly record struct PageWindow(int? Offset, int? Limit, int? CurrentPage, int? PageSize)
    {
        public IQueryable<T> Apply<T>(IQueryable<T> query)
        {
            if (Offset is { } skip) query = query.Skip(skip);
            return Limit is { } take ? query.Take(take) : query;
        }
    }

    private PageWindow GetPagingWindow(object input)
    {
        ApplyHostPagingDefaults(input);
        if (input is not IHasRequestLimitedResult limit || input is IHasRequestPage { DisablePage: true })
            return default;

        var page = input as IHasRequestPage;
        long? offset = (limit as IHasRequestSkipCount)?.SkipCount;
        if (page is not null && (page.Page is not null || offset is null))
            offset = ((page.Page ??= 1) - 1L) * limit.MaxResultCount;

        if (offset is < 0 or > int.MaxValue)
            throw new ModelQueryNormalizationException("Page starts at 1. The row offset must fit in a nonnegative Int32.");

        var skip = (int?)offset;
        if (page is not null) page.SkipCount = skip;
        var keyset = limit is IHasRequestKeysetPage request && request.HasUsingKeyset();
        return new PageWindow(keyset ? null : skip, limit.MaxResultCount, page?.Page, page?.MaxResultCount);
    }

    private static bool ShouldSkipEntityCount(object input)
        => input is IHasRequestFeature feature && feature.GetSetting()?.ShouldJumpCount() is true;

    private void ApplyHostPagingDefaults(object input)
    {
        if (input is LimitedResultRequestDto request) request.ApplyDefaults(pagination.Value);
    }
}
