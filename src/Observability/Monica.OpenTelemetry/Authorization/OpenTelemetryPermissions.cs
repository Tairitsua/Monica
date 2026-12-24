using Monica.Core.Authorization.Models;

namespace Monica.Modules;

/// <summary>Operational permissions for OpenTelemetry.</summary>
public static class OpenTelemetryPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "OpenTelemetry";

    /// <summary>Inspect metric snapshots, series tags and samples.</summary>
    public const string View = "OpenTelemetry.View";

    /// <summary>Declares the shared permission for both data access and the optional dashboard.</summary>
    public static void Declare(ModuleAuthorizationOption options) =>
        options.AddPermissions(Group, PermissionScope.Operational,
            permissions => permissions.Read(View, PermissionTraits.Sensitive), typeof(ModuleOpenTelemetry));
}
