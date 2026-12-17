using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Monica.UI.Hosting;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Exposes the immutable page and navigation catalog composed by the Monica UI host at startup.
/// </summary>
/// <remarks>
/// The host seals all <see cref="INavigationRegistryBuilder"/> contributions at the beginning of endpoint
/// configuration and publishes one stable snapshot for the lifetime of the host. Calls made before that point fail;
/// normal Razor component rendering occurs after sealing and can safely read this catalog. Returned collections are
/// read-only snapshots and must not be used as a registration surface.
/// </remarks>
public interface IPageCatalog
{
    /// <summary>
    /// Gets module and host product page assemblies that the Blazor router must discover in addition to Monica.UI.Host.
    /// </summary>
    /// <returns>A new array in deterministic assembly-name order.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when called before the UI host seals startup registrations during endpoint configuration.
    /// </exception>
    Assembly[] GetAdditionalAssemblies();

    /// <summary>
    /// Determines whether the exact component type is enabled for routing in this host, independently of access policies.
    /// </summary>
    /// <remarks>
    /// Host system pages and routes from explicitly selected host product assemblies are enabled without registration.
    /// Module pages, including optional pages in Monica.UI.Console, require a component registration even when hidden from navigation.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when called before the UI host seals startup registrations during endpoint configuration.
    /// </exception>
    bool IsComponentEnabled(Type pageComponentType);

    /// <summary>Returns the owning document, or null for a system page or a disabled component.</summary>
    /// <remarks>All aliases share the same owner. Always check enablement before rendering.</remarks>
    UISurface? GetSurface(Type componentType);

    /// <summary>Looks up a registered Console page by its exact component type.</summary>
    bool TryGetRegisteredPage(Type componentType, [NotNullWhen(true)] out PageDefinition? page);

    /// <summary>Looks up an exact registered Razor template, ignoring case and surrounding slashes.</summary>
    /// <remarks>Includes hidden and parameterized templates. Concrete parameter values are never matched.</remarks>
    bool TryGetRegisteredPage(string routeTemplate, [NotNullWhen(true)] out PageDefinition? page);

    /// <summary>Gets every distinct permission required by the registered component.</summary>
    /// <remarks>Available after the host seals registrations. Component enablement is evaluated separately.</remarks>
    IReadOnlyList<string> GetRequiredPermissions(Type pageComponentType);

    /// <summary>
    /// Gets all registered pages in deterministic route order.
    /// </summary>
    /// <returns>The immutable page snapshot for the current host.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when called before the UI host seals startup registrations during endpoint configuration.
    /// </exception>
    IReadOnlyList<PageDefinition> GetRegisteredPages();

    /// <summary>
    /// Gets all registered navigation items in deterministic configured order.
    /// </summary>
    /// <returns>The immutable navigation-item snapshot for the current host.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when called before the UI host seals startup registrations during endpoint configuration.
    /// </exception>
    IReadOnlyList<NavigationItem> GetNavItems();

    /// <summary>
    /// Gets all category definitions in deterministic configured order, including nested categories.
    /// </summary>
    /// <returns>The immutable navigation-category snapshot for the current host.</returns>
    /// <remarks>
    /// This flat snapshot retains each category's parent identity. The shell builds a hierarchy after evaluating
    /// page access so empty and unauthorized branches do not expose navigation labels.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when called before the UI host seals startup registrations during endpoint configuration.
    /// </exception>
    IReadOnlyList<NavigationCategoryDefinition> GetNavigationCategories();
}
