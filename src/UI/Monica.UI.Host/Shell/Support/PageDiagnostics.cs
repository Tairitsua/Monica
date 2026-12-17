using System.Collections.Immutable;
using Monica.Core.Authorization;
using Monica.Core.Modularity.Models;
using Monica.UI.Hosting;
using Monica.UI.Shell.Models;

namespace Monica.UI.Shell.Support;

/// <summary>Reads static page evidence from the sealed UI host without evaluating caller access.</summary>
/// <remarks>Registered by ModuleUIHost. Use <see cref="PageAccessEvaluator"/> for live admission decisions.</remarks>
public sealed class PageDiagnostics(IPageCatalog pages, IPermissionCatalog permissions)
{
    /// <summary>Explains the exact component, including its declared routes even when unregistered.</summary>
    /// <exception cref="InvalidOperationException">The host has not sealed its catalog during endpoint mapping.</exception>
    public PageExplanation ExplainPage(Type componentType)
    {
        pages.TryGetRegisteredPage(componentType, out var page);
        var surface = pages.GetSurface(componentType);
        var enabled = pages.IsComponentEnabled(componentType);
        var attributes = PageAuthorizationMetadata.For(componentType);
        return new PageExplanation
        {
            ComponentName = componentType.Name,
            ComponentFullName = componentType.FullName ?? componentType.Name,
            AssemblyName = componentType.Assembly.GetName().Name ?? string.Empty,
            OwnerModuleId = page?.OwnerModuleType is { } owner ? ModuleKey.FromModuleType(owner).Id : null,
            AdmissionKind = surface switch
            {
                UISurface.Console => PageAdmissionKind.RegisteredConsole,
                UISurface.Product => PageAdmissionKind.ProductAssembly,
                _ => enabled ? PageAdmissionKind.System : PageAdmissionKind.Unregistered
            },
            Surface = surface,
            IsEnabled = enabled,
            DeclaredRoutes = page is null ? PageRegistry.GetDeclaredRoutes(componentType) : [.. page.RouteTemplates],
            PrimaryRoute = page?.PrimaryRoute,
            RequiredPermissions = [.. pages.GetRequiredPermissions(componentType).Select(permissions.GetPolicy)
                .Select(static policy => new PagePermissionExplanation(
                    policy.Permission, policy.RuleKind, policy.EffectiveResourceMode))],
            AllowsAnonymous = attributes.AllowsAnonymous,
            AuthorizePolicies = [.. attributes.Authorize.Select(static data => data.Policy).OfType<string>()
                .Where(static policy => !string.IsNullOrWhiteSpace(policy))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            AuthorizeRoles = SplitNames(attributes.Authorize.Select(static data => data.Roles)),
            AuthorizeAuthenticationSchemes = SplitNames(attributes.Authorize.Select(static data => data.AuthenticationSchemes)),
            HasAdditionalRequirements = attributes.Requirements.Length != 0,
            NavigationDestinations = page is null ? [] : [.. pages.GetNavItems()
                .Where(item => item.Page.ComponentType == componentType)
                .Select(static item => new PageNavigationDestination(
                    item.Route, item.Href, item.CategoryId.Value, item.Order, item.Icon,
                    item.DisplayName.Key ?? item.DisplayName.Fallback, item.DisplayName.ResourceType?.FullName,
                    item.Description?.Key ?? item.Description?.Fallback, item.Description?.ResourceType?.FullName))],
            FocusScope = page?.FocusScope,
            DefaultFocusMode = page?.DefaultFocusMode ?? false,
            HomePriority = page?.HomePriority
        };
    }

    private static ImmutableArray<string> SplitNames(IEnumerable<string?> values) =>
        [.. values.OfType<string>()
            .SelectMany(static value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
