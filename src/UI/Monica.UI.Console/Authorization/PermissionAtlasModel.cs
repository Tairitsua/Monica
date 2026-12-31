using Microsoft.Extensions.Localization;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Localization.Abstractions;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.UI.Icons;
using Monica.UI.Localization;
using Monica.UI.Routing;
using Monica.UI.Shared.Components.Visual;

namespace Monica.UI.Authorization;

/// <summary>A localized destination. A null address denotes a label without an authorized link.</summary>
public sealed record PermissionPlace(string Title, string? Href);

/// <summary>An action shown in either the service or personal atlas. Only service rows carry policy metadata.</summary>
public sealed record PermissionItem(
    string Name, string Action, string ShortAction, string Group, string GroupLabel, PermissionScope Scope, PermissionEffect Effect,
    bool PageRequirement, PermissionPlace[] Places)
{
    // Only service rows carry rule metadata. A catalog reader never receives a full policy.
    public ModuleCatalogPermission? Rule { get; init; }
    public PermissionPolicySnapshot? Details { get; init; }
    public PermissionAvailability? Access { get; init; }
    public bool HighRisk => Rule is { } rule &&
        (rule.Traits & (PermissionTraits.Destructive | PermissionTraits.HostControl)) != 0;
    public MoVisualRole Role => Access is { } access ? PermissionAtlasModel.RoleOf(access) : PermissionAtlasModel.RoleOf(Rule!.RuleKind);
}

/// <summary>An ordered group of actions visible in this projection.</summary>
public sealed record PermissionGroup(string Name, string Label, string Icon, PermissionScope Scope,
    PermissionItem[] Items, int Gaps);

internal sealed record PermissionAtlasModel(PermissionGroup[] Groups, bool CanBrowse, bool CanInspect, bool AllGranted)
{
    public PermissionItem[] Items { get; } = Groups.SelectMany(group => group.Items).ToArray();

    internal static readonly PermissionRuleKind[] Rules = [
        PermissionRuleKind.Unconfigured, PermissionRuleKind.Deny, PermissionRuleKind.Policy,
        PermissionRuleKind.Grant, PermissionRuleKind.Authenticated, PermissionRuleKind.AllowAnonymous
    ];
    internal static readonly PermissionEffect[] Effects = [PermissionEffect.Read, PermissionEffect.Execute, PermissionEffect.Write];
    internal static readonly PermissionTraits[] Traits = [PermissionTraits.Sensitive, PermissionTraits.Destructive, PermissionTraits.HostControl];
    internal static readonly PermissionAvailability[] States = [PermissionAvailability.Allowed, PermissionAvailability.RequiresResource, PermissionAvailability.Denied];

    public static MoVisualRole RoleOf(PermissionAvailability state) => state switch
    {
        PermissionAvailability.Allowed => MoVisualRole.Success,
        PermissionAvailability.RequiresResource => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    public static string StateIcon(PermissionAvailability state) => state switch
    {
        PermissionAvailability.Allowed => MoIcons.Check,
        PermissionAvailability.RequiresResource => MoIcons.Key,
        _ => MoIcons.Lock
    };

    public static MoVisualRole RoleOf(PermissionRuleKind kind) => kind switch
    {
        PermissionRuleKind.Unconfigured => MoVisualRole.Warning,
        PermissionRuleKind.Deny => MoVisualRole.Error,
        PermissionRuleKind.Policy => MoVisualRole.Third,
        PermissionRuleKind.Grant => MoVisualRole.Success,
        PermissionRuleKind.Authenticated => MoVisualRole.Primary,
        _ => MoVisualRole.Info
    };

    public static string RuleIcon(PermissionRuleKind kind) => kind switch
    {
        PermissionRuleKind.Unconfigured => MoIcons.Warning,
        PermissionRuleKind.Deny => MoIcons.Ban,
        PermissionRuleKind.Policy => MoIcons.ShieldCheck,
        PermissionRuleKind.Grant => MoIcons.BadgeCheck,
        PermissionRuleKind.Authenticated => MoIcons.User,
        _ => MoIcons.Globe
    };
}

/// <summary>Builds a fresh view for each visit. Holds no principal, decision or page snapshot between calls.</summary>
internal sealed class PermissionPresentation(
    IPermissionCatalog permissions, IPageCatalog pages, IPageAccess access, PermissionViewState views,
    ILocalizationCatalog text, IStringLocalizer<PermissionLabelResource> labels)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public async Task<PermissionAtlasModel> ForAccountAsync(CancellationToken token)
    {
        var navigation = await access.GetAuthorizedNavigationAsync(token);
        var canBrowse = navigation.Any(item => item.Href == WorkbenchRoutes.Permissions);
        var declarations = permissions.Permissions;
        var decisions = await views.EvaluateBatchAsync(declarations.Select(p => p.Name), token);
        var places = Destinations(navigation, personal: true);
        var groups = Group(declarations, canBrowse, definition =>
        {
            var state = decisions[definition.Name].Availability;
            // A visible operation may need a specific job. A missing resource alone does not
            // entitle a caller to discover an unrelated permission or a hidden destination.
            if (!canBrowse && state != PermissionAvailability.Allowed &&
                !(state == PermissionAvailability.RequiresResource && places[definition.Name].Any())) return null;
            var item = Describe(definition, places);
            return item with { Access = state, Places = state == PermissionAvailability.Denied ? [] : item.Places };
        });
        var confirmed = declarations.Count > 0 && declarations.All(d => decisions[d.Name].IsAllowed);
        return new(groups, canBrowse, false, confirmed);
    }

    public async Task<PermissionAtlasModel> ForServiceAsync(IReadOnlyList<ModuleCatalogPermission> rules,
        IReadOnlyList<PermissionPolicySnapshot>? details, CancellationToken token)
    {
        var navigation = await access.GetAuthorizedNavigationAsync(token);
        var places = Destinations(navigation, personal: false);
        var byName = rules.ToDictionary(p => p.Permission, Names);
        var full = details?.ToDictionary(p => p.Permission, Names);
        var groups = Group(rules.Select(r => permissions.GetRequired(r.Permission)), true, definition =>
            Describe(definition, places) with { Rule = byName[definition.Name], Details = full?[definition.Name] });
        return new(groups, true, full is not null, false);
    }

    private PermissionGroup[] Group(IEnumerable<PermissionDefinition> declarations, bool catalogVisible,
        Func<PermissionDefinition, PermissionItem?> project)
    {
        // Keep stable group positions when the personal view discloses only part of an inventory.
        return declarations.GroupBy(d => d.Group, Names)
            .OrderByDescending(g => catalogVisible && g.Any(d => permissions.GetPolicy(d.Name).RuleKind == PermissionRuleKind.Unconfigured))
            .ThenByDescending(g => g.Count()).ThenBy(g => g.First().Scope == PermissionScope.Application)
            .ThenByDescending(g => g.Key.Length).ThenBy(g => g.Key, Names)
            .Select(group =>
            {
                var rows = group.Select(project).OfType<PermissionItem>().ToArray();
                return new PermissionGroup(group.Key, rows.FirstOrDefault()?.GroupLabel ?? group.Key, GroupIcon(group.Key),
                    group.First().Scope, rows, rows.Count(r => r.Rule?.RuleKind == PermissionRuleKind.Unconfigured));
            }).Where(g => g.Items.Length > 0).ToArray();
    }

    private PermissionItem Describe(PermissionDefinition definition,
        ILookup<string, (string Permission, PermissionPlace Page, bool Required)> places)
    {
        var name = definition.Name;
        var suffix = name.StartsWith(definition.Group + ".", StringComparison.OrdinalIgnoreCase)
            ? name[(definition.Group.Length + 1)..] : name;
        var group = Label(labels[$"Groups:{definition.Group}"], definition.Group);
        var shortAction = Label(labels[$"Actions:{name}"], Label(labels[$"Actions:{suffix}"], suffix));
        // An application can supply its own localized description. A unique page title is
        // useful as a caption, but it never grants a link for another action in the group.
        if (definition.Scope == PermissionScope.Application)
        {
            var titles = places[definition.Group + ".View"].Where(p => p.Required && p.Page.Href is not null)
                .Select(p => p.Page.Title).Distinct().Take(2).ToArray();
            if (titles.Length == 1) group = titles[0];
        }
        var action = definition is { DescriptionKey: { } key, LocalizationResourceType: { } resource }
            && text.IsRegistered(resource) && text.For(resource)[key] is { ResourceNotFound: false } localized
                ? localized.Value : Label(labels[$"Names:{name}"], $"{group} · {shortAction}");
        var links = places[name];
        return new(name, action, shortAction, definition.Group, group, definition.Scope, definition.Effect,
            links.Any(link => link.Required), links.Select(link => link.Page).Distinct().ToArray());
    }

    private static string Label(LocalizedString label, string fallback) => label.ResourceNotFound ? fallback : label.Value;

    private ILookup<string, (string Permission, PermissionPlace Page, bool Required)> Destinations(
        IReadOnlyList<NavigationItem> navigation, bool personal)
    {
        var visible = navigation.Select(item => item.Href).ToHashSet(Names);
        var links = new List<(string Permission, PermissionPlace Page, bool Required)>();
        var byRoute = new Dictionary<string, PermissionPlace>(Names);
        foreach (var item in personal ? navigation : pages.GetNavItems())
        {
            var page = new PermissionPlace(item.ResolveText(text), visible.Contains(item.Href) ? item.Href : null);
            byRoute[item.Href] = page;
            foreach (var permission in item.Page.RequiredPermissions) links.Add((permission, page, true));
        }
        if (!personal)
        {
            foreach (var hidden in pages.GetRegisteredPages().Where(p => p.PrimaryRoute is null))
            {
                var page = new PermissionPlace(hidden.ResolveDisplayName(text), null);
                foreach (var permission in hidden.RequiredPermissions) links.Add((permission, page, true));
                foreach (var route in hidden.RouteTemplates) byRoute.TryAdd("/" + route, page);
            }
        }
        // Action locations are independent of page admission. Never fabricate a link for
        // a module that is absent, a parameterized detail, or an unauthorized page.
        foreach (var (permission, routes) in Locations)
            foreach (var route in routes)
                if (byRoute.TryGetValue(route, out var page)) links.Add((permission, page, false));
        return links.ToLookup(l => l.Permission, Names);
    }

    private static readonly (string Name, string[] Routes)[] Locations = [
        ("JobScheduler.Trigger", [WorkbenchRoutes.JobCatalog, WorkbenchRoutes.JobDetail]),
        ("JobScheduler.Cancel", [WorkbenchRoutes.JobExecutions, WorkbenchRoutes.JobDetail]),
        ("JobScheduler.UpdatePolicy", [WorkbenchRoutes.JobCatalog, WorkbenchRoutes.JobDetail]),
        ("JobScheduler.RemoveDefinition", [WorkbenchRoutes.JobCleanup]),
        ("JobScheduler.RetireOwner", [WorkbenchRoutes.JobCleanup]),
        ("FileOps.Download", [WorkbenchRoutes.Files]), ("FileOps.Write", [WorkbenchRoutes.Files]),
        ("FileOps.Delete", [WorkbenchRoutes.Files]), ("Git.Sync", [WorkbenchRoutes.GitRepositories]),
        ("Git.Delete", [WorkbenchRoutes.GitRepositories]), ("Logging.Download", [WorkbenchRoutes.LogFiles])
    ];

    private static string GroupIcon(string group) => group switch
    {
        "AI" => MoIcons.Sparkle, "BuildingBlocks" => MoIcons.Braces, "Configuration" => MoIcons.Settings,
        "DataChannel" => MoIcons.Route, "DependencyInjection" => MoIcons.ListTree, "EventBus" => MoIcons.Network,
        "ExecutionPipeline" => MoIcons.Workflow, "ExecutionTiming" => MoIcons.Timer, "FileOps" => MoIcons.Folder,
        "Git" => MoIcons.Code, "HealthCheck" => MoIcons.HeartPulse, "JobScheduler" => MoIcons.CalendarCheck,
        "K8S" => MoIcons.Server, "Kafka" => MoIcons.Radio, "Locker" => MoIcons.Key, "Logging" => MoIcons.FileText,
        "Markdown" or "Swagger" => MoIcons.Book, "Mcp" => MoIcons.Plug, "MemoryAnalysis" => MoIcons.Cpu,
        "ModelQuery" => MoIcons.FileSearch, "ModuleSystem" => MoIcons.Layers, "ObservableInstance" => MoIcons.Pulse,
        "OpenTelemetry" => MoIcons.ChartLine, "Repository" or "StateStore" => MoIcons.Database,
        "Seeder" => MoIcons.Sprout, "ServiceDiscovery" => MoIcons.Cloud, "SignalR" => MoIcons.Cable,
        "StackTrace" => MoIcons.Bug, "SystemInfo" => MoIcons.Server, "Terminal" => MoIcons.Terminal,
        _ => MoIcons.Grid
    };
}
