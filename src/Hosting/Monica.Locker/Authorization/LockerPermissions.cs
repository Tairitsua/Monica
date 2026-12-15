using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
namespace Monica.Modules;

/// <summary>Operational permissions declared by Locker.</summary>
public static class LockerPermissions
{
    public const string View = "Locker.View";

    internal static void Declare(ModuleDescriptor module)
        => module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions("Locker", PermissionScope.Operational,
                p => p.Read(View, PermissionTraits.Sensitive), typeof(ModuleLocker)));
}
