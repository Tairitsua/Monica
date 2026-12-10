using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Describes one authorized navigation destination after its display metadata has been localized.
/// </summary>
/// <param name="Item">The registered navigation destination used for access checks and navigation.</param>
/// <param name="Title">The localized page title.</param>
/// <param name="Description">The localized page summary, category summary, or destination fallback.</param>
/// <param name="CategoryBreadcrumb">The localized category ancestry used for display and searching.</param>
/// <param name="RootCategory">The localized root category shown as a result badge.</param>
/// <param name="Icon">The registered page icon, root category icon, or shell folder fallback.</param>
/// <param name="RootCategoryId">The stable identity of the root navigation category for culture-independent grouping and filtering.</param>
/// <param name="RootCategoryIcon">The root category icon or shell shapes fallback for grouped section headers.</param>
internal sealed record NavigationSearchEntry(
    NavigationItem Item,
    string Title,
    string Description,
    string CategoryBreadcrumb,
    string RootCategory,
    string? Icon,
    NavigationCategoryId? RootCategoryId = null,
    string? RootCategoryIcon = null);
