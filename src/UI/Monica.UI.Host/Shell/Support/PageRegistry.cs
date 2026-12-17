using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Localization.Abstractions;
using Monica.UI.Hosting;
using Monica.UI.Pages;
using Monica.UI.Shell.Components;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>
/// Stores startup-only page, category, and navigation contributions for one Monica host.
/// </summary>
internal sealed class PageRegistry(ILocalizationCatalog localization, IPermissionCatalog permissions)
    : INavigationRegistryBuilder, IPageCatalog
{
    private readonly HashSet<Assembly> _hostPageAssemblies = [];
    private readonly Dictionary<NavigationCategoryId, NavigationCategoryDefinition> _categories = [];
    private readonly List<(Type Component, PageRegistration Registration)> _registrations = [];
    private readonly Lock _sync = new();
    private volatile Snapshot? _snapshot;

    internal void AddHostPageAssembly(Assembly assembly)
    {
        lock (_sync)
        {
            EnsureMutable();
            if (assembly != typeof(AppRouter).Assembly)
            {
                _hostPageAssemblies.Add(assembly);
            }
        }
    }

    /// <inheritdoc />
    public NavigationCategoryId RegisterCategory(
        string categoryId,
        string displayName,
        int order = 0,
        NavigationCategoryId? parentId = null,
        string? icon = null,
        string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (description is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(description);
        }
        return RegisterCategoryCore(
            new NavigationCategoryDefinition(
                NavigationCategoryId.Create(categoryId),
                UIRegistryText.Literal(displayName),
                order,
                parentId,
                icon,
                description is null ? null : UIRegistryText.Literal(description)));
    }

    /// <inheritdoc />
    public NavigationCategoryId RegisterLocalizedCategory<TResource>(
        string categoryId,
        string displayNameKey,
        int order = 0,
        NavigationCategoryId? parentId = null,
        string? icon = null,
        string? descriptionKey = null)
        where TResource : class, ILocalizationResource
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayNameKey);
        if (descriptionKey is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(descriptionKey);
        }
        return RegisterCategoryCore(
            new NavigationCategoryDefinition(
                NavigationCategoryId.Create(categoryId),
                UIRegistryText.Localized<TResource>(displayNameKey),
                order,
                parentId,
                icon,
                descriptionKey is null ? null : UIRegistryText.Localized<TResource>(descriptionKey)));
    }

    /// <inheritdoc />
    public void AddPage<TPage>(PageRegistration registration) where TPage : ComponentBase
    {
        ArgumentNullException.ThrowIfNull(registration);
        lock (_sync)
        {
            EnsureMutable();
            _registrations.Add((typeof(TPage), registration));
        }
    }

    /// <inheritdoc />
    public bool TryGetRegisteredPage(Type componentType, [NotNullWhen(true)] out PageDefinition? page)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        return GetSnapshot().ByComponent.TryGetValue(componentType, out page);
    }

    /// <inheritdoc />
    public bool TryGetRegisteredPage(string routeTemplate, [NotNullWhen(true)] out PageDefinition? page)
    {
        if (string.IsNullOrWhiteSpace(routeTemplate))
        {
            page = null;
            return false;
        }

        return GetSnapshot().ByTemplate.TryGetValue(NormalizeRoute(routeTemplate), out page);
    }

    /// <inheritdoc />
    public IReadOnlyList<PageDefinition> GetRegisteredPages() => GetSnapshot().Pages;

    /// <inheritdoc />
    public IReadOnlyList<NavigationItem> GetNavItems() => GetSnapshot().NavigationItems;

    /// <inheritdoc />
    public IReadOnlyList<NavigationCategoryDefinition> GetNavigationCategories() => GetSnapshot().Categories;

    /// <inheritdoc />
    public Assembly[] GetAdditionalAssemblies()
    {
        return GetSnapshot().Assemblies.ToArray();
    }

    /// <inheritdoc />
    public bool IsComponentEnabled(Type pageComponentType)
    {
        var snapshot = GetSnapshot();
        return pageComponentType == typeof(ErrorPage)
               || pageComponentType == typeof(NotFoundPage)
               || snapshot.HostPageAssemblies.Contains(pageComponentType.Assembly)
               || snapshot.ByComponent.ContainsKey(pageComponentType);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetRequiredPermissions(Type pageComponentType) =>
        TryGetRegisteredPage(pageComponentType, out var page) ? page.RequiredPermissions : [];

    /// <inheritdoc />
    public UISurface? GetSurface(Type componentType)
    {
        var snapshot = GetSnapshot();
        if (snapshot.ByComponent.ContainsKey(componentType))
            return UISurface.Console;
        return snapshot.HostPageAssemblies.Contains(componentType.Assembly) ? UISurface.Product : null;
    }

    internal void Seal()
    {
        lock (_sync)
        {
            if (_snapshot is not null)
            {
                return;
            }

            ValidateCategoryHierarchy();
            foreach (var category in _categories.Values)
            {
                ValidateText(category.DisplayName, category.Id.Value);
                ValidateText(category.Description, category.Id.Value);
            }

            var byComponent = new Dictionary<Type, PageDefinition>();
            var byTemplate = new Dictionary<string, PageDefinition>(StringComparer.OrdinalIgnoreCase);
            var navigation = new List<NavigationItem>();
            foreach (var (component, registration) in _registrations)
            {
                if (_hostPageAssemblies.Contains(component.Assembly))
                    throw new InvalidOperationException(
                        $"Console page '{component.FullName}' belongs to a product assembly. Register each assembly on only one surface.");
                if (byComponent.ContainsKey(component))
                    throw new InvalidOperationException($"Console page '{component.FullName}' was registered more than once.");

                var page = CreatePage(component, registration);
                byComponent.Add(component, page);
                foreach (var template in page.RouteTemplates)
                {
                    if (!byTemplate.TryAdd(template, page))
                        throw new InvalidOperationException(
                            $"UI route '/{template}' is already registered by component '{byTemplate[template].ComponentType.FullName}' " +
                            $"and cannot also map to '{component.FullName}'.");
                }

                AddNavigation(page, registration.Navigation, navigation);
            }

            _snapshot = new Snapshot(
                _hostPageAssemblies.Concat(byComponent.Keys.Select(static component => component.Assembly))
                    .Where(static assembly => assembly != typeof(AppRouter).Assembly)
                    .Distinct()
                    .OrderBy(static assembly => assembly.FullName, StringComparer.Ordinal)
                    .ToArray(),
                _hostPageAssemblies.ToFrozenSet(),
                byComponent.ToFrozenDictionary(),
                byTemplate.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                byComponent.Values
                    .OrderBy(static page => page.PrimaryRoute ?? page.RouteTemplates[0], StringComparer.OrdinalIgnoreCase)
                    .ToList().AsReadOnly(),
                navigation
                    .OrderBy(static item => item.Order)
                    .ThenBy(static item => item.Route, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static item => item.CategoryId.Value, StringComparer.Ordinal)
                    .ToList().AsReadOnly(),
                _categories.Values
                    .OrderBy(static category => category.Order)
                    .ThenBy(static category => category.Id.Value, StringComparer.Ordinal)
                    .ToList().AsReadOnly());
            _registrations.Clear();
        }
    }

    internal static ImmutableArray<string> GetDeclaredRoutes(Type component) =>
        [.. component.GetCustomAttributes<RouteAttribute>(inherit: false)
            .Select(static attribute => NormalizeRoute(attribute.Template))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];

    private PageDefinition CreatePage(Type component, PageRegistration registration)
    {
        var templates = GetDeclaredRoutes(component);
        if (templates.IsEmpty)
            throw new InvalidOperationException($"Console page '{component.FullName}' must declare at least one [Route].");

        var concrete = templates.Where(IsConcrete).ToArray();
        var primary = registration.PrimaryRoute is { } route
            ? ResolveDestination(component, concrete, route)
            : concrete.Length == 1 ? concrete[0] : null;
        if (registration.HomePriority.HasValue && primary is null)
            throw new InvalidOperationException($"Console page '{component.FullName}' needs a concrete PrimaryRoute for HomePriority.");

        ValidateText(registration.Title, component.Name);
        ValidateText(registration.Description, component.Name);
        var required = registration.RequiredPermissions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var permission in required)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(permission);
            if (permissions.GetPolicy(permission).EffectiveResourceMode == PermissionResourceMode.Required)
                throw new InvalidOperationException(
                    $"Permission '{permission}' requires a resource that page '{component.FullName}' cannot supply during preflight.");
        }

        return new PageDefinition(component, registration, templates, primary, required.AsReadOnly());
    }

    private void AddNavigation(PageDefinition page, IReadOnlyList<PageNavigationRegistration> entries, List<NavigationItem> navigation)
    {
        if (entries.Count == 0) return;

        var destinations = new HashSet<(NavigationCategoryId Category, string Route)>();
        foreach (var entry in entries)
        {
            var route = entry.Route is { } target
                ? ResolveDestination(page.ComponentType, page.RouteTemplates, target)
                : page.PrimaryRoute ?? throw new InvalidOperationException(
                    $"Navigation for '{page.ComponentType.FullName}' needs an explicit route or a concrete PrimaryRoute.");
            if (!_categories.ContainsKey(entry.CategoryId))
                throw new InvalidOperationException($"Navigation for '/{route}' references unregistered category '{entry.CategoryId}'.");
            if (!destinations.Add((entry.CategoryId, route)))
                throw new InvalidOperationException($"Duplicate navigation destination '/{route}' in category '{entry.CategoryId}'.");

            ValidateText(entry.Title, route);
            ValidateText(entry.Description, route);
            navigation.Add(new NavigationItem(page, route, entry));
        }
    }

    private void ValidateText(UIRegistryText? text, string owner)
    {
        if (text?.ResourceType is { } resource && !localization.IsRegistered(resource))
            throw new InvalidOperationException(
                $"UI text '{text.Key}' for '{owner}' references unregistered localization resource '{resource.FullName}'.");
    }

    private static string NormalizeRoute(string route) => route.Trim().Trim('/');

    internal static bool IsConcrete(string route) => route.IndexOfAny(['{', '}']) < 0;

    private static string ResolveDestination(Type component, IReadOnlyList<string> templates, string route)
    {
        var normalized = NormalizeRoute(route);
        if (IsConcrete(normalized) && templates.FirstOrDefault(template =>
                string.Equals(template, normalized, StringComparison.OrdinalIgnoreCase)) is { } declared)
            return declared;

        throw new InvalidOperationException($"'{route}' must be a concrete route declared on '{component.FullName}'.");
    }

    private NavigationCategoryId RegisterCategoryCore(NavigationCategoryDefinition category)
    {
        lock (_sync)
        {
            EnsureMutable();

            if (!_categories.TryGetValue(category.Id, out var existing))
            {
                _categories.Add(category.Id, category);
                return category.Id;
            }

            if (existing.HasSameRegistrationAs(category))
            {
                return existing.Id;
            }

            throw new InvalidOperationException(
                $"Navigation category '{existing.Id}' is already registered with a different label, resource, order, parent, icon, or description.");
        }
    }

    private void ValidateCategoryHierarchy()
    {
        var missingParentIds = _categories.Values
            .Where(static category => category.ParentId is not null)
            .Select(static category => category.ParentId!)
            .Distinct()
            .Where(parentId => !_categories.ContainsKey(parentId))
            .OrderBy(static parentId => parentId.Value, StringComparer.Ordinal)
            .ToArray();

        if (missingParentIds.Length > 0)
        {
            throw new InvalidOperationException(
                "Navigation categories reference unregistered parents: " +
                string.Join(", ", missingParentIds.Select(static parentId => $"'{parentId}'")) + ".");
        }

        var completed = new HashSet<NavigationCategoryId>();
        foreach (var category in _categories.Values.OrderBy(static category => category.Id.Value, StringComparer.Ordinal))
        {
            var ancestry = new HashSet<NavigationCategoryId>();
            var current = category;
            while (!completed.Contains(current.Id))
            {
                if (!ancestry.Add(current.Id))
                {
                    throw new InvalidOperationException(
                        $"Navigation category hierarchy contains a cycle at '{current.Id}'.");
                }

                if (current.ParentId is null)
                {
                    break;
                }

                current = _categories[current.ParentId];
            }

            completed.UnionWith(ancestry);
        }
    }

    private Snapshot GetSnapshot() => _snapshot ?? throw new InvalidOperationException(
        "The page catalog is not available until the UI host completes startup registration.");

    private void EnsureMutable()
    {
        if (_snapshot is not null)
        {
            throw new InvalidOperationException(
                "The page registry has already been sealed. Register pages and categories during application startup.");
        }
    }

    private sealed record Snapshot(
        IReadOnlyList<Assembly> Assemblies,
        FrozenSet<Assembly> HostPageAssemblies,
        FrozenDictionary<Type, PageDefinition> ByComponent,
        FrozenDictionary<string, PageDefinition> ByTemplate,
        IReadOnlyList<PageDefinition> Pages,
        IReadOnlyList<NavigationItem> NavigationItems,
        IReadOnlyList<NavigationCategoryDefinition> Categories);
}
