namespace Monica.UI.Shell.State;

/// <summary>
/// Browser preferences for sortable, paged tables.
/// </summary>
/// <param name="SortBy">The workbench's stable sort field, or null to select its default.</param>
/// <param name="SortDescending">Whether the selected field is sorted in descending order.</param>
/// <param name="PageSize">Number of rows requested per page.</param>
public record TablePersistenceState(string? SortBy, bool SortDescending, int PageSize);
