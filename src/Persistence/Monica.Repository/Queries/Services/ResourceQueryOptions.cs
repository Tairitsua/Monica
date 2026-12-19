using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Models;
using Monica.ModelQuery.Exceptions;
using Monica.Repository.Queries.Abstractions;

namespace Monica.Repository.Queries.Services;

internal readonly struct ResourceQueryOptions<TEntity>
{
    private readonly int? _page;
    private readonly int? _pageSize;
    private readonly int? _skip;

    public ResourceQueryOptions(IHasRequestLimitedResult input, ModelQueryPaginationOptions pagination,
        bool sharded, Func<IQueryable<TEntity>, IQueryable<TEntity>>? defaultOrder)
    {
        Limit = input is LimitedResultRequestDto dto ? dto.GetMaxResultCount(pagination) : input.MaxResultCount;
        _skip = (input as IHasRequestSkipCount)?.SkipCount;
        if (input is IHasRequestPage page)
        {
            Disabled = page.DisablePage is true;
            _page = page.Page ?? (_skip is null ? 1 : null);
            _pageSize = Limit;
        }

        Cursor = (input as IHasRequestKeysetPage)?.Cursor;
        Sorting = (input as IHasRequestSorting)?.Sorting;
        Distinct = (input as IHasRequestFeature)?.GetSetting()?.FeatureFlags?.HasFlag(ERequestFeature.Distinct) is true;
        Sharded = sharded;
        DefaultOrder = defaultOrder;
    }

    public int Limit { get; }
    public bool Disabled { get; }
    public string? Cursor { get; }
    public bool HasCursor => !string.IsNullOrWhiteSpace(Cursor);
    public string? Sorting { get; }
    public bool Distinct { get; }
    public bool Sharded { get; }
    public Func<IQueryable<TEntity>, IQueryable<TEntity>>? DefaultOrder { get; }

    // Streams use the captured limit but never compute or validate a page offset.
    public ResourcePageWindow GetPageWindow()
    {
        if (Disabled) return default;
        long? offset = _page is { } page ? (page - 1L) * Limit : _skip;
        if (offset is < 0 or > int.MaxValue)
            throw new ModelQueryNormalizationException("Page starts at 1. The row offset must fit in a nonnegative Int32.");

        return new ResourcePageWindow(HasCursor ? null : (int?)offset, Limit, _page, _pageSize);
    }
}
