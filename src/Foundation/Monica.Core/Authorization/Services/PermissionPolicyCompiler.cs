using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization.Models;
using Monica.Modules;

namespace Monica.Core.Authorization;

internal sealed class PermissionCatalog(
    IReadOnlyList<PermissionDefinition> permissions,
    IReadOnlyList<PermissionPolicySnapshot> policies) : IPermissionCatalog
{
    private readonly FrozenDictionary<string, PermissionDefinition> _definitions =
        permissions.ToFrozenDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
    private readonly FrozenDictionary<string, PermissionPolicySnapshot> _policies =
        policies.ToFrozenDictionary(p => p.Permission, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<PermissionDefinition> Permissions { get; } = permissions;
    public IReadOnlyList<PermissionPolicySnapshot> Policies { get; } = policies;

    public PermissionDefinition GetRequired(string name) => _definitions.TryGetValue(name, out var permission)
        ? permission : throw new InvalidOperationException($"Unknown Monica permission '{name}'.");

    public bool TryGet(string name, [NotNullWhen(true)] out PermissionDefinition? permission)
        => _definitions.TryGetValue(name, out permission);

    public PermissionPolicySnapshot GetPolicy(string name) => _policies.TryGetValue(name, out var policy)
        ? policy : throw new InvalidOperationException($"Unknown Monica permission '{name}'.");
}

internal sealed class PermissionPolicyCompiler(IOptions<ModuleAuthorizationOption> configuration)
    : IPostConfigureOptions<AuthorizationOptions>
{
    private readonly Lock _gate = new();
    private List<(string Name, AuthorizationPolicy Policy)>? _compiled;
    internal IPermissionCatalog Catalog { get; private set; } = null!;

    public void PostConfigure(string? name, AuthorizationOptions options)
    {
        if (name != Options.DefaultName) return;
        // Options snapshots and the default provider can use separate options instances.
        lock (_gate)
        {
            _compiled ??= Compile(configuration.Value, options);
            foreach (var (policyName, policy) in _compiled)
            {
                if (options.GetPolicy(policyName) is not null)
                    throw new InvalidOperationException($"Policy '{policyName}' uses the reserved Monica policy prefix.");
                options.AddPolicy(policyName, policy);
            }
        }
    }

    private List<(string, AuthorizationPolicy)> Compile(ModuleAuthorizationOption configuration, AuthorizationOptions options)
    {
        var definitions = new Dictionary<string, PermissionDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var permission in configuration.Definitions)
        {
            if (!definitions.TryAdd(permission.Name, permission) && definitions[permission.Name] != permission)
                throw new InvalidOperationException($"Conflicting declarations for Monica permission '{permission.Name}'.");
        }

        foreach (var rule in configuration.Rules.Where(r => r.Kind == PermissionRuleKind.Policy))
        {
            var policyName = rule.Value!;
            if (policyName.StartsWith(PermissionPolicyNames.Prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"RequirePolicy cannot reference Monica policy '{policyName}'.");
            var policy = options.GetPolicy(policyName)
                ?? throw new InvalidOperationException($"Static authorization policy '{policyName}' was not registered.");
            if (policy.AuthenticationSchemes.Count != 0)
                throw new InvalidOperationException($"Policy '{policyName}' cannot specify authentication schemes for cross-entry authorization.");
        }

        var policies = new List<(string, AuthorizationPolicy)>();
        var snapshots = new List<PermissionPolicySnapshot>();
        foreach (var permission in definitions.Values)
        {
            var rule = SelectRule(permission, configuration.Rules);
            var kind = rule?.Kind ?? PermissionRuleKind.Unconfigured;
            var reason = kind switch
            {
                PermissionRuleKind.Unconfigured => "Unconfigured",
                PermissionRuleKind.Deny => rule!.Value,
                _ => null
            };
            var builder = new AuthorizationPolicyBuilder();
            switch (kind)
            {
                case PermissionRuleKind.AllowAnonymous:
                    builder.RequireAssertion(_ => true);
                    break;
                case PermissionRuleKind.Authenticated:
                    builder.RequireAuthenticatedUser();
                    break;
                case PermissionRuleKind.Policy:
                    builder.Combine(options.GetPolicy(rule!.Value!)!);
                    break;
                case PermissionRuleKind.Grant:
                    builder.RequireAuthenticatedUser().AddRequirements(new PermissionGrantRequirement(permission));
                    break;
                default:
                    builder.AddRequirements(new DeniedPermissionRequirement(kind));
                    break;
            }

            var mode = permission.ResourceMode;
            if (rule is not null)
            {
                foreach (var (resource, create) in rule.Requirements)
                {
                    if (resource is not null)
                    {
                        if (permission.ResourceType is null || !resource.IsAssignableFrom(permission.ResourceType))
                            throw new InvalidOperationException($"Permission '{permission.Name}' does not support resource requirement '{resource}'.");
                        mode = PermissionResourceMode.Required;
                    }
                    builder.AddRequirements(create(permission) ??
                        throw new InvalidOperationException($"Null authorization requirement for '{permission.Name}'."));
                }
            }
            if (mode == PermissionResourceMode.Required)
                builder.RequireAssertion(context => permission.ResourceType!.IsInstanceOfType(context.Resource));

            var policyName = PermissionPolicyNames.For(permission.Name);
            policies.Add((policyName, builder.Build()));
            snapshots.Add(new(permission.Name, kind, policyName, mode, permission.ResourceType, reason,
                rule?.Description ?? "Unconfigured", permission.Group, permission.Scope, permission.Effect, permission.Traits));
        }

        Catalog = new PermissionCatalog(Array.AsReadOnly(definitions.Values.ToArray()), snapshots.AsReadOnly());
        return policies;
    }

    private static PermissionRule? SelectRule(PermissionDefinition permission, IEnumerable<PermissionRule> rules)
    {
        var matches = rules.Where(rule => rule.Selector.Matches(permission))
            .OrderByDescending(rule => rule.Kind == PermissionRuleKind.Deny)
            .ThenByDescending(rule => rule.Selector.Tier).Take(2).ToArray();
        if (matches.Length == 0) return null;
        var winner = matches[0];
        if (matches.Length == 2 && winner.Selector.Tier == matches[1].Selector.Tier
            && (winner.Kind == PermissionRuleKind.Deny) == (matches[1].Kind == PermissionRuleKind.Deny))
            throw new InvalidOperationException($"Conflicting authorization rules for '{permission.Name}': " +
                $"{winner.Description} and {matches[1].Description}.");
        return winner;
    }

    internal sealed record DeniedPermissionRequirement(PermissionRuleKind Kind) : IAuthorizationRequirement, IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            context.Fail();
            return Task.CompletedTask;
        }
    }
}
