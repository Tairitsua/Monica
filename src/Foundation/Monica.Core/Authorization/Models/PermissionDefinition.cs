namespace Monica.Core.Authorization.Models;

/// <summary>Separates application decisions from infrastructure operations.</summary>
public enum PermissionScope { Application, Operational }

/// <summary>Describes the intent of a permission, without implying other permissions.</summary>
public enum PermissionEffect { Read, Execute, Write }

/// <summary>Independent risk markers available to host rule selectors.</summary>
[Flags]
public enum PermissionTraits { None = 0, Sensitive = 1, Destructive = 2, HostControl = 4 }

/// <summary>Supported resources are optional until a host adds a resource requirement.</summary>
public enum PermissionResourceMode { None, Supported, Required }

/// <summary>An immutable permission declaration. Names are unique across the host, ignoring case.</summary>
public sealed record PermissionDefinition
{
    /// <summary>Declares a permission. Resource mode and type must be specified together.</summary>
    public PermissionDefinition(string name, string group, PermissionScope scope, PermissionEffect effect,
        PermissionTraits traits = PermissionTraits.None, Type? resourceType = null,
        PermissionResourceMode resourceMode = PermissionResourceMode.None, string? descriptionKey = null,
        Type? localizationResourceType = null, Type? ownerModuleType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        if ((resourceMode == PermissionResourceMode.None) != (resourceType is null))
            throw new ArgumentException($"Permission '{name}' has inconsistent resource type and mode.", nameof(resourceType));
        Name = name;
        Group = group;
        Scope = scope;
        Effect = effect;
        Traits = traits;
        ResourceType = resourceType;
        ResourceMode = resourceMode;
        DescriptionKey = descriptionKey;
        LocalizationResourceType = localizationResourceType;
        OwnerModuleType = ownerModuleType;
    }

    public string Name { get; }
    public string Group { get; }
    public PermissionScope Scope { get; }
    public PermissionEffect Effect { get; }
    public PermissionTraits Traits { get; }
    public Type? ResourceType { get; }
    public PermissionResourceMode ResourceMode { get; }
    public string? DescriptionKey { get; }
    public Type? LocalizationResourceType { get; }
    public Type? OwnerModuleType { get; }
}

/// <summary>Identifies the complete winning rule in startup diagnostics.</summary>
public enum PermissionRuleKind { Unconfigured, Deny, AllowAnonymous, Authenticated, Policy, Grant }

/// <summary>Host diagnostics from policy compilation. Never send rule details to an untrusted caller.</summary>
public sealed record PermissionPolicySnapshot(string Permission, PermissionRuleKind RuleKind, string PolicyName,
    PermissionResourceMode EffectiveResourceMode, Type? ResourceType, string? ReasonCode, string Source,
    string OwnerGroup, PermissionScope Scope, PermissionEffect Effect, PermissionTraits Traits)
{
    /// <summary>Whether the decision must wait for a resource. A denied or unconfigured rule never grants access.</summary>
    public bool NeedsResourceForDecision() => EffectiveResourceMode == PermissionResourceMode.Required
        && RuleKind is not (PermissionRuleKind.Deny or PermissionRuleKind.Unconfigured);
}
