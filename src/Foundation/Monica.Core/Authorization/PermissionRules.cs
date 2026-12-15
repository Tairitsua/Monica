using Microsoft.AspNetCore.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Modules;

namespace Monica.Core.Authorization;

/// <summary>Hosts may grant the operation by succeeding this requirement in any native authorization handler.</summary>
public sealed record PermissionGrantRequirement(PermissionDefinition Permission) : IAuthorizationRequirement;

/// <summary>Names the reserved, case-insensitive policy namespace owned by Monica.</summary>
public static class PermissionPolicyNames
{
    public const string Prefix = "monica:perm:";

    /// <summary>Returns the native policy name for a declared permission.</summary>
    public static string For(string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        return Prefix + permission;
    }
}

/// <summary>A scope default, optionally narrowed by a startup-only predicate.</summary>
public sealed class PermissionScopeSelector : PermissionSelector
{
    internal PermissionScopeSelector(ModuleAuthorizationOption options, PermissionScope scope)
        : base(options, 1, scope.ToString(), p => p.Scope == scope) { }

    /// <summary>Matches a subset of this scope, taking precedence over the scope default.</summary>
    public PermissionSelector Where(Func<PermissionDefinition, bool> filter)
        => new(Options, 2, $"{Source}.Where", p => Matches(p) && filter(p));
}

/// <summary>Selects one complete native policy. Denials override all other actions.</summary>
public class PermissionSelector
{
    internal ModuleAuthorizationOption Options { get; }
    internal int Tier { get; }
    internal string Source { get; }
    internal Func<PermissionDefinition, bool> Matches { get; }

    internal PermissionSelector(ModuleAuthorizationOption options, int tier, string source, Func<PermissionDefinition, bool> matches)
        => (Options, Tier, Source, Matches) = (options, tier, source, matches);

    /// <summary>Permits unauthenticated callers subject to any additional requirements.</summary>
    public PermissionRule AllowAnonymous() => Add(PermissionRuleKind.AllowAnonymous);

    /// <summary>Always rejects the operation. Supply only a safe message key.</summary>
    public void Deny(string? reasonCode = null) => Add(PermissionRuleKind.Deny, reasonCode ?? "Denied");

    /// <summary>Requires an authenticated identity.</summary>
    public PermissionRule RequireAuthenticated() => Add(PermissionRuleKind.Authenticated);

    /// <summary>Expands a registered static policy without HTTP authentication schemes at startup.</summary>
    public PermissionRule RequirePolicy(string policyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        return Add(PermissionRuleKind.Policy, policyName);
    }

    /// <summary>Requires authentication and at least one handler granting this permission.</summary>
    public PermissionRule RequireGrant() => Add(PermissionRuleKind.Grant);

    private PermissionRule Add(PermissionRuleKind kind, string? value = null)
    {
        var rule = new PermissionRule(this, kind, value);
        Options.Rules.Add(rule);
        return rule;
    }
}

/// <summary>Additional requirements are mandatory and belong only to this rule.</summary>
public sealed class PermissionRule
{
    internal PermissionSelector Selector { get; }
    internal PermissionRuleKind Kind { get; }
    internal string? Value { get; }
    internal List<(Type? Resource, Func<PermissionDefinition, IAuthorizationRequirement> Create)> Requirements { get; } = [];
    internal string Description => $"{Selector.Source}.{Kind}({Value})";

    internal PermissionRule(PermissionSelector selector, PermissionRuleKind kind, string? value)
        => (Selector, Kind, Value) = (selector, kind, value);

    /// <summary>Adds a mandatory, reusable native requirement.</summary>
    public PermissionRule AddRequirement(IAuthorizationRequirement requirement) => AddRequirement(_ => requirement);

    /// <summary>Creates a mandatory requirement once per winning permission.</summary>
    public PermissionRule AddRequirement(Func<PermissionDefinition, IAuthorizationRequirement> factory)
    {
        Requirements.Add((null, factory));
        return this;
    }

    /// <summary>Requires a compatible resource and an additional native requirement.</summary>
    public PermissionRule AddResourceRequirement<TResource>(IAuthorizationRequirement requirement)
        => AddResourceRequirement<TResource>(_ => requirement);

    /// <summary>Elevates an optional resource to required and creates a mandatory requirement at startup.</summary>
    public PermissionRule AddResourceRequirement<TResource>(Func<PermissionDefinition, IAuthorizationRequirement> factory)
    {
        Requirements.Add((typeof(TResource), factory));
        return this;
    }
}
