using Microsoft.AspNetCore.Components;
using Monica.Core.Localization.Abstractions;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Collects startup-only Blazor page and navigation contributions from Monica UI modules.
/// </summary>
/// <remarks>
/// The host passes this write-only contract to module-owned UI registration callbacks during application startup before
/// routing. Contributors cannot inspect or seal the catalog, so one module cannot accidentally prevent later modules
/// from registering their contributions. The host seals the registry when endpoint configuration begins; callers
/// must not retain this writer or attempt to mutate it after their callback returns.
/// </remarks>
public interface INavigationRegistryBuilder
{
    /// <summary>
    /// Registers a category with literal display text.
    /// </summary>
    /// <param name="categoryId">The durable category identifier.</param>
    /// <param name="displayName">The category label.</param>
    /// <param name="order">The category order. Lower values render first.</param>
    /// <param name="parentId">The optional parent category. The default is a top-level category.</param>
    /// <param name="icon">The optional category icon. The default is <see langword="null"/>.</param>
    /// <param name="description">An optional nonblank explanation of the category's capabilities. The default is null.</param>
    /// <returns>The validated category identifier for use by page registrations.</returns>
    /// <remarks>
    /// A parent may be registered by a later module; every parent must exist and the hierarchy must be acyclic when
    /// startup registration is sealed. Categories with no authorized descendant pages are omitted by the shell.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="categoryId"/> is not a valid category identifier or
    /// <paramref name="displayName"/> is null, empty, or whitespace, or a supplied <paramref name="description"/> is blank.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the registry has been sealed, or when the identifier was already registered with a different
    /// label, description, order, parent, or icon.
    /// </exception>
    NavigationCategoryId RegisterCategory(
        string categoryId,
        string displayName,
        int order = 0,
        NavigationCategoryId? parentId = null,
        string? icon = null,
        string? description = null);

    /// <summary>
    /// Registers a category localized through a module-owned resource marker type.
    /// </summary>
    /// <typeparam name="TResource">The localization resource marker owned by the contributing module.</typeparam>
    /// <param name="categoryId">The durable category identifier.</param>
    /// <param name="displayNameKey">The localization key for the category label.</param>
    /// <param name="order">The category order. Lower values render first.</param>
    /// <param name="parentId">The optional parent category. The default is a top-level category.</param>
    /// <param name="icon">The optional category icon. The default is <see langword="null"/>.</param>
    /// <param name="descriptionKey">An optional nonblank category description key in <typeparamref name="TResource"/>. The default is null.</param>
    /// <returns>The validated category identifier for use by page registrations.</returns>
    /// <remarks>
    /// The contributing module must add <typeparamref name="TResource"/> to the Localization module's resource catalog.
    /// A parent may be registered by a later module; every parent must exist and the hierarchy must be acyclic when
    /// startup registration is sealed. Categories with no authorized descendant pages are omitted by the shell.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="categoryId"/> is not a valid category identifier or
    /// <paramref name="displayNameKey"/> is null, empty, or whitespace, or a supplied <paramref name="descriptionKey"/> is blank.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the registry has been sealed, or when the identifier was already registered with a different
    /// localization resource, key, description, order, parent, or icon.
    /// </exception>
    NavigationCategoryId RegisterLocalizedCategory<TResource>(
        string categoryId,
        string displayNameKey,
        int order = 0,
        NavigationCategoryId? parentId = null,
        string? icon = null,
        string? descriptionKey = null)
        where TResource : class, ILocalizationResource;

    /// <summary>Registers a Console component once for all its declared Razor routes.</summary>
    /// <typeparam name="TPage">The routed component that owns the page and its access requirements.</typeparam>
    /// <param name="registration">Page metadata and zero or more concrete navigation destinations.</param>
    /// <remarks>
    /// The host validates component and route uniqueness, concrete destinations, category references,
    /// localization resources and resource-independent permissions when it seals the catalog.
    /// A page with several concrete routes needs an explicit primary route for automatic home selection
    /// or navigation entries that omit their route.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The registry has already been sealed.</exception>
    void AddPage<TPage>(PageRegistration registration) where TPage : ComponentBase;
}
