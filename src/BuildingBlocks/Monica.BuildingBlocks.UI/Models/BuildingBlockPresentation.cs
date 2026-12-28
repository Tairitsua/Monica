using Monica.BuildingBlocks.Models;
using Monica.Core.ApplicationRoles;
using Monica.UI.Icons;
using Monica.UI.Routing;

namespace Monica.BuildingBlocks.UI.Models;

internal static class BuildingBlockPresentation
{
    internal static readonly string[] Layers = ["app", "messaging", "domain"];
    internal static readonly BuildingBlockCoverageKind[] Coverage = Enum.GetValues<BuildingBlockCoverageKind>();

    internal static (string Layer, string Icon, int Stratum, bool Complex, bool Entry) Kind(BuildingBlockKind kind) => kind switch
    {
        BuildingBlockKind.GrpcApi => ("app", MoIcons.Plug, 0, true, true),
        BuildingBlockKind.RecurringJob => ("app", MoIcons.History, 0, true, true),
        BuildingBlockKind.TriggeredJob => ("app", MoIcons.Clock, 0, true, true),
        BuildingBlockKind.HostedService => ("app", MoIcons.HardHat, 0, true, true),
        BuildingBlockKind.DataChannelSetup => ("app", MoIcons.Network, 0, false, true),
        BuildingBlockKind.Seeder => ("app", MoIcons.Sprout, 0, false, true),
        BuildingBlockKind.DistributedEventHandler => ("messaging", MoIcons.CalendarCheck, 0, true, true),
        BuildingBlockKind.CommandHandler => ("app", MoIcons.Briefcase, 1, true, true),
        BuildingBlockKind.QueryHandler => ("app", MoIcons.FileSearch, 1, true, true),
        BuildingBlockKind.ResourceService => ("app", MoIcons.FolderOpen, 1, true, true),
        BuildingBlockKind.ApplicationContract => ("app", MoIcons.NotebookEdit, 0, true, false),
        BuildingBlockKind.LocalEventHandler => ("messaging", MoIcons.CalendarDays, 1, true, false),
        BuildingBlockKind.DomainEvent => ("messaging", MoIcons.Calendar, 2, false, false),
        BuildingBlockKind.EventBus => ("messaging", MoIcons.Network, 2, false, false),
        BuildingBlockKind.DomainService => ("domain", MoIcons.Building, 2, true, false),
        BuildingBlockKind.Actor => ("domain", MoIcons.User, 2, true, false),
        BuildingBlockKind.Repository => ("domain", MoIcons.Database, 3, false, false),
        BuildingBlockKind.Entity => ("domain", MoIcons.Table, 4, false, false),
        BuildingBlockKind.Configuration => ("domain", MoIcons.Settings, 4, false, false),
        BuildingBlockKind.StateStore => ("domain", MoIcons.Cpu, 4, false, false),
        _ => ("domain", MoIcons.Package, 2, false, false)
    };

    internal static string LayerRole(string layer) => layer switch
    {
        "app" => "primary",
        "messaging" => "info",
        _ => "third"
    };

    internal static string TierId(BuildingBlockStructuralTier? tier) => tier switch
    {
        BuildingBlockStructuralTier.Role => "role",
        BuildingBlockStructuralTier.DomainCore => "domainCore",
        BuildingBlockStructuralTier.Platform => "platform",
        BuildingBlockStructuralTier.Host => "host",
        _ => ""
    };

    internal static string TierRole(BuildingBlockStructuralTier? tier) => tier switch
    {
        BuildingBlockStructuralTier.Role => "primary",
        BuildingBlockStructuralTier.DomainCore => "third",
        BuildingBlockStructuralTier.Platform => "info",
        _ => "neutral"
    };

    internal static string RuntimeRole(BuildingBlockRuntimeStatus? status) => status switch
    {
        BuildingBlockRuntimeStatus.Healthy => "success",
        BuildingBlockRuntimeStatus.Degraded => "warning",
        BuildingBlockRuntimeStatus.Unhealthy => "error",
        BuildingBlockRuntimeStatus.Shared => "third",
        BuildingBlockRuntimeStatus.HostActive => "primary",
        BuildingBlockRuntimeStatus.Initializing => "info",
        _ => "neutral"
    };

    internal static string RuntimeRole(RoleHealthStatus status) => RuntimeRole(Enum.Parse<BuildingBlockRuntimeStatus>(status.ToString()));

    internal static string CoverageRole(BuildingBlockCoverageKind kind) => kind switch
    {
        BuildingBlockCoverageKind.Metadata => "primary",
        BuildingBlockCoverageKind.Description => "info",
        BuildingBlockCoverageKind.Ownership => "success",
        _ => "third"
    };

    internal static string AlertRole(EAlertLevel level) => level switch
    {
        EAlertLevel.Error => "error",
        EAlertLevel.Warning => "warning",
        _ => "info"
    };

    internal static bool Covered(BuildingBlockSummary block, BuildingBlockCoverageKind kind) => kind switch
    {
        BuildingBlockCoverageKind.Metadata => block.HasExplicitMetadata,
        BuildingBlockCoverageKind.Description => !string.IsNullOrWhiteSpace(block.Description),
        BuildingBlockCoverageKind.Ownership => !string.IsNullOrWhiteSpace(block.Owner),
        BuildingBlockCoverageKind.Requirements => block.RequirementCount > 0,
        _ => false
    };

    internal static string? RoleLink(BuildingBlockRuntimePosture? runtime) => runtime?.EffectiveRoleId is { } role
        ? RoleLink(role, runtime.Status == BuildingBlockRuntimeStatus.Inactive) : null;

    internal static string RoleLink(string role, bool inactive)
        => WorkbenchRoutes.RuntimeRoles.TrimStart('/') + "?role=" + Uri.EscapeDataString(role) + (inactive ? "&inactive=1" : "");

    internal static string? RoutingLink(BuildingBlockRuntimePosture? runtime) => runtime switch
    {
        { IsLocallyAvailable: false } or { Status: BuildingBlockRuntimeStatus.Inactive } => BuildingBlocksView.DependenciesUrl,
        { EffectiveRoleId: not null } or { RequiredRole: not null } => BuildingBlocksView.RoleDependenciesUrl,
        _ => null
    };

    internal static int Degree(BuildingBlockSummary block) => block.Dependencies.Count + block.DependedByCount;

    internal static string DomainBucket(BuildingBlockSummary block) => block.Structure?.DomainId
        ?? (block.Structure?.Tier == BuildingBlockStructuralTier.Host ? "__host__" : block.Structure?.AssemblyName ?? "__shared__");

    internal static string StructureLabel(BuildingBlockSummary block) => block.Structure?.RoleId ?? block.Structure?.AssemblyName ?? "";
}
