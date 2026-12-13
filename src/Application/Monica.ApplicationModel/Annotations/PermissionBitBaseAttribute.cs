using Monica.ApplicationModel.Abstractions;

namespace Monica.ApplicationModel.Annotations;

/// <summary>Declares permission metadata on an enum field without depending on an authorization runtime.</summary>
/// <param name="permissionName">The permission's display name.</param>
/// <param name="parentKey">The parent enum member name, or null for a root permission.</param>
[AttributeUsage(AttributeTargets.Field)]
public abstract class PermissionBitBaseAttribute(string permissionName, string? parentKey = null) : Attribute, IPermissionBitData
{
    /// <summary>
    /// Friendly name for the permission
    /// </summary>
    public string PermissionName { get; set; } = permissionName;
    /// <summary>
    /// Permission description
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Parent permission key (use nameof(enum))
    /// </summary>
    public string? ParentKey { get; set; } = parentKey;
}
