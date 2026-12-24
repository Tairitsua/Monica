namespace Monica.Core.ApplicationRoles;

/// <summary>Reads static ownership and the placement frozen during host composition.</summary>
public interface IRolePlacement
{
    /// <summary>Returns whether this host is assigned the role.</summary>
    bool IsRoleActive(string roleId);

    /// <summary>Resolves the assigned resource owner, including a domain background role, or null for host infrastructure.</summary>
    string? GetRoleId(Type implementationType, Type? registrationOwner = null);

    /// <summary>Validates declared role identifiers and returns the subset assigned to the current AppId.</summary>
    IReadOnlyList<string> GetAssignedRoles(IReadOnlyList<string> requiredByRoles);
}
