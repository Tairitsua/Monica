using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Core.Authorization.Models;

namespace Monica.Core.Authorization;

internal sealed class PermissionStartupValidator(IPermissionCatalog catalog, IAuthorizationPolicyProvider provider,
    IOptions<AuthorizationOptions> options, IHostEnvironment environment, ILogger<PermissionStartupValidator> logger) : IHostedService
{
    internal IEndpointRouteBuilder? Routes { get; set; }
    internal IReadOnlyList<Type> ExecutionTypes { get; set; } = [];

    // Without ModuleAuthorization no hosted validator runs. Only explicitly public routes are valid.
    internal static void ValidateAnonymousOnly(IEndpointRouteBuilder group)
    {
        foreach (var endpoint in group.DataSources.SelectMany(source => source.Endpoints))
        {
            if (endpoint.Metadata.GetMetadata<PermissionEndpointMetadata>() is not null)
                throw new InvalidOperationException($"Operational endpoint '{endpoint.DisplayName}' requires ModuleAuthorization.");
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
                throw MissingContract(endpoint.DisplayName);
        }
    }

    private static InvalidOperationException MissingContract(string? name) =>
        new($"Operational endpoint '{name}' has no explicit access contract.");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var policy in catalog.Policies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolved = await provider.GetPolicyAsync(policy.PolicyName);
            var compiled = options.Value.GetPolicy(policy.PolicyName)!;
            if (resolved is null || resolved.AuthenticationSchemes.Count != 0 ||
                !resolved.Requirements.SequenceEqual(compiled.Requirements))
                throw new InvalidOperationException($"The host policy provider cannot resolve the compiled policy '{policy.PolicyName}'.");
        }

        if (Routes is not null)
        {
            foreach (var endpoint in Routes.DataSources.SelectMany(source => source.Endpoints))
            {
                var metadata = endpoint.Metadata;
                var direct = Validate(metadata.OfType<IAuthorizeData>(), metadata.OfType<IAllowAnonymous>().Any(),
                    endpoint.DisplayName ?? "HTTP endpoint");
                var contracts = metadata.GetOrderedMetadata<PermissionEndpointMetadata>();
                foreach (var contract in contracts) catalog.GetRequired(contract.Permission);
                if (metadata.GetMetadata<OperationalAccessContract>() is not null
                    && metadata.GetMetadata<IAllowAnonymous>() is null
                    && !contracts.Any(contract => contract.InFacade || direct))
                    throw MissingContract(endpoint.DisplayName);
            }
        }

        foreach (var type in ExecutionTypes)
        {
            var hasPermission = type.IsDefined(typeof(RequirePermissionAttribute), true);
            if (hasPermission)
                Validate(ExecutionAuthorizationMetadata.GetAuthorizationData(null, type),
                    ExecutionAuthorizationMetadata.AllowsAnonymous(null, type), type.FullName ?? type.Name);
            foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Instance |
                         System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                if (!method.IsDefined(typeof(RequirePermissionAttribute), true)
                    && !(hasPermission && method.IsDefined(typeof(AllowAnonymousAttribute), true))) continue;
                Validate(ExecutionAuthorizationMetadata.GetAuthorizationData(method, type),
                    ExecutionAuthorizationMetadata.AllowsAnonymous(method, type), $"{type.FullName}.{method.Name}");
            }
        }

        if (!environment.IsDevelopment()) return;
        foreach (var group in catalog.Policies.Where(p => p.Scope == PermissionScope.Operational)
                     .GroupBy(p => p.OwnerGroup, StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.All(p => p.RuleKind == PermissionRuleKind.Unconfigured)))
        {
            logger.LogWarning("Operational permissions in {Group} are denied by default. Configure " +
                              "monica.AddAuthorization(a => a.ForGroup(\"{GroupName}\").RequireAuthenticated())", group.Key, group.Key);
        }
    }

    private bool Validate(IEnumerable<IAuthorizeData> data, bool anonymous, string location)
    {
        var found = false;
        foreach (var item in data)
        {
            if (item.Policy is not { } policy ||
                !policy.StartsWith(PermissionPolicyNames.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            var name = policy[PermissionPolicyNames.Prefix.Length..];
            if (anonymous)
                throw new InvalidOperationException($"'{location}' combines AllowAnonymous and RequirePermission('{name}').");
            if (catalog.GetPolicy(name).EffectiveResourceMode == PermissionResourceMode.Required)
                throw new InvalidOperationException($"Permission '{name}' requires a resource at '{location}'. Authorize inside the facade or handler.");
        }
        return found;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
