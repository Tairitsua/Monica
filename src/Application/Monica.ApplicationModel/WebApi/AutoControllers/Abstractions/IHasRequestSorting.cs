namespace Monica.WebApi.AutoControllers.Abstractions;

/// <summary>
/// Indicates that the request supports sorting.
/// </summary>
public interface IHasRequestSorting
{
    /// <summary>
    /// Comma-separated, case-insensitive readable CLR property paths, each with an optional
    /// direction (<c>asc</c>, <c>ascending</c>, <c>desc</c>, or <c>descending</c>).
    /// Omit the direction for ascending order. Null requests the default order; empty or invalid clauses are rejected.
    /// </summary>
    /// <example>
    /// Examples:
    /// "Name"
    /// "Name DESC"
    /// "Name ASC, Age DESC"
    /// "Customer.Name ASC, Id DESC"
    /// </example>
    public string? Sorting { get; set; }
}
