using Monica.ApplicationModel.ModelQuery.Abstractions;

namespace Monica.ApplicationModel.ModelQuery.Models;

/// <summary>
/// Default paged CRUD request DTO.
/// </summary>
public class CrudPageRequestDto : LimitedResultRequestDto, IModelFilterRequest, IFieldSelectionRequest, IHasRequestPage, IHasRequestFeature, IHasRequestSorting, IHasRequestKeysetPage
{
    /// <inheritdoc />
    public int? Page { get; set; }

    /// <inheritdoc />
    public bool? DisablePage { get; set; }

    /// <inheritdoc />
    public string? Filter { get; set; }

    /// <inheritdoc />
    public string? SearchText { get; set; }

    /// <inheritdoc />
    public string[]? SearchFields { get; set; }

    /// <inheritdoc />
    public string[]? IncludeFields { get; set; }

    /// <inheritdoc />
    public string[]? ExcludeFields { get; set; }

    /// <inheritdoc />
    public string? Features { get; set; }

    /// <inheritdoc />
    public int? SkipCount { get; set; }

    /// <inheritdoc />
    public string? Sorting { get; set; }

    /// <inheritdoc />
    public string? Cursor { get; set; }

    /// <inheritdoc />
    protected override int GetMaximumResultCount(ModelQueryPaginationOptions pagination)
    {
        return pagination.MaximumCrudResultCount;
    }
}
