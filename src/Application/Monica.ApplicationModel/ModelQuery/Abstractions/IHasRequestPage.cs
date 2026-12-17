using System.ComponentModel.DataAnnotations;

namespace Monica.ApplicationModel.ModelQuery.Abstractions;

/// <summary>
/// Indicates that the request supports paging.
/// </summary>
public interface IHasRequestPage : IHasRequestSkipCount
{
    /// <summary>
    /// One-based page number. When supplied, it takes precedence over <see cref="IHasRequestSkipCount.SkipCount"/>.
    /// For paged reads, the computed offset must fit in a nonnegative <see cref="int"/>.
    /// </summary>
    public int? Page { get; set; }

    /// <summary>
    /// Disables paging and returns all data.
    /// </summary>
    public bool? DisablePage { get; set; }
}


/// <summary>
/// Indicates that the request limits the maximum number of returned items.
/// </summary>
public interface IHasRequestLimitedResult
{
    /// <summary>
    /// Maximum number of items returned per response. In paged queries, this is the page size.
    /// </summary>
    [Range(1, 2147483647)]
    public int MaxResultCount { get; set; }
}

/// <summary>
/// Indicates that the request supports skipping a number of items.
/// </summary>
public interface IHasRequestSkipCount : IHasRequestLimitedResult
{
    /// <summary>
    /// Number of items to skip starting from the first item on the first page.
    /// </summary>
    [Range(0, 2147483647)]
    public int? SkipCount { get; set; }
}

/// <summary>
/// Indicates that the request supports keyset pagination.
/// </summary>
public interface IHasRequestKeysetPage : IHasRequestLimitedResult
{
    public string? Cursor { get; set; }

    bool HasUsingKeyset()
    {
        return !string.IsNullOrWhiteSpace(Cursor);
    }
}
