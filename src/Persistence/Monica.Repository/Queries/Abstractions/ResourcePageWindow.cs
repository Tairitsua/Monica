namespace Monica.Repository.Queries.Abstractions;

/// <summary>A normalized page window for a single query or a combined result.</summary>
/// <param name="Offset">Rows to skip, absent for cursor-based or unpaged reads.</param>
/// <param name="Limit">Maximum rows to return, absent when paging is disabled.</param>
/// <param name="CurrentPage">One-based page number when using page numbers.</param>
/// <param name="PageSize">Page size for a paged request supporting numbered pages.</param>
public readonly record struct ResourcePageWindow(int? Offset, int? Limit, int? CurrentPage, int? PageSize)
{
    /// <summary>Applies the offset and limit to an ordered source without enumerating it.</summary>
    public IQueryable<T> Apply<T>(IQueryable<T> query)
    {
        if (Offset is { } skip) query = query.Skip(skip);
        return Limit is { } take ? query.Take(take) : query;
    }
}
