using System.Diagnostics.CodeAnalysis;
using Monica.Core.Authorization.Models;

namespace Monica.Core.Authorization;

/// <summary>Host-wide immutable declarations and startup policy diagnostics, indexed without regard to case.</summary>
public interface IPermissionCatalog
{
    IReadOnlyList<PermissionDefinition> Permissions { get; }
    IReadOnlyList<PermissionPolicySnapshot> Policies { get; }

    /// <summary>Returns a declaration or throws for an unknown name.</summary>
    PermissionDefinition GetRequired(string name);
    bool TryGet(string name, [NotNullWhen(true)] out PermissionDefinition? permission);

    /// <summary>Returns the compiled policy metadata without evaluating a host selector.</summary>
    PermissionPolicySnapshot GetPolicy(string name);
}
