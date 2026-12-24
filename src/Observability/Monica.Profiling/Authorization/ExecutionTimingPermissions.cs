using Monica.Core.Authorization.Models;

namespace Monica.Modules;

/// <summary>Operational permissions for ExecutionTiming.</summary>
public static class ExecutionTimingPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "ExecutionTiming";

    /// <summary>Read running operations and timing statistics.</summary>
    public const string View = "ExecutionTiming.View";

    /// <summary>Declares the shared permission for both data access and the optional dashboard.</summary>
    public static void Declare(ModuleAuthorizationOption options) =>
        options.AddPermissions(Group, PermissionScope.Operational,
            permissions => permissions.Read(View), typeof(ModuleExecutionTiming));
}
