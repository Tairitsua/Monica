using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;

namespace Monica.Modules;

/// <summary>Independent operational permissions for Locker.</summary>
public static class LockerPermissions
{
    /// <summary>Group used by host authorization selectors.</summary>
    public const string Group = "Locker";
    /// <summary>Inspect lease inventory and resource evidence.</summary>
    public const string View = "Locker.View";
    /// <summary>Revoke the current grant for a configured lease resource.</summary>
    public const string Revoke = "Locker.Revoke";

    internal static void Declare(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(LockerPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(LockerPermissions.View, PermissionTraits.Sensitive);
                permissions.Write(LockerPermissions.Revoke, PermissionTraits.Destructive);
            }, typeof(ModuleLocker)));
    }
}
