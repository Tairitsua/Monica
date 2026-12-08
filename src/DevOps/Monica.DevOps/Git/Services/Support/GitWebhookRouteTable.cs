using System.Collections.Frozen;
using Microsoft.Extensions.DependencyInjection;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Providers;
using Monica.Modules;

namespace Monica.DevOps.Git.Services.Support;

internal readonly record struct GitWebhookProviderServiceKey(Type ProviderType);

internal sealed record RegisteredWebhookRoute(string RouteSegment, GitWebhookProviderServiceKey ServiceKey);

internal sealed class GitWebhookRouteTable(Dictionary<string, RegisteredWebhookRoute> routes)
{
    public FrozenDictionary<string, RegisteredWebhookRoute> Routes { get; } =
        routes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
}

internal sealed class GitWebhookRegistrationState
{
    private readonly List<(string RouteSegment, Type ProviderType)> _registrations = [];

    public void Add(string routeSegment, Type providerType) => _registrations.Add((routeSegment, providerType));

    public GitWebhookRouteTable Complete(ModuleGitOption options)
    {
        var routes = new Dictionary<string, RegisteredWebhookRoute>(StringComparer.OrdinalIgnoreCase);
        foreach (var (routeSegment, providerType) in _registrations)
        {
            if (string.IsNullOrEmpty(routeSegment) || routeSegment is "." or ".."
                || !routeSegment.All(static character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                throw new InvalidOperationException(
                    "A Git webhook route segment must be non-empty, contain only ASCII letters, digits, '.', '_' or '-', " +
                    "and must not be '.' or '..'.");
            }

            if (routes.TryGetValue(routeSegment, out var existing))
            {
                if (existing.ServiceKey.ProviderType != providerType)
                {
                    throw new InvalidOperationException(
                        $"Git webhook route '{routeSegment}' is registered by both '{existing.ServiceKey.ProviderType.FullName}' " +
                        $"and '{providerType.FullName}'. Each route must have a single provider type.");
                }

                continue;
            }

            routes.Add(routeSegment, new RegisteredWebhookRoute(routeSegment, new GitWebhookProviderServiceKey(providerType)));
        }

        if (routes.Values.Any(static route => typeof(GitHubWebhookProviderBase).IsAssignableFrom(route.ServiceKey.ProviderType))
            && string.IsNullOrWhiteSpace(options.GitHubWebhook.Secret))
        {
            throw new InvalidOperationException(
                "GitHubWebhook.Secret must be configured with non-blank text when registering a GitHub webhook provider. " +
                "Set it through UseGitHubWebhookProvider(options => options.Secret = ...) or ModuleGitOption.");
        }

        var hasValidGitLabToken = options.GitLabWebhook.FreezeTokenHash();
        if (routes.Values.Any(static route => typeof(GitLabWebhookProviderBase).IsAssignableFrom(route.ServiceKey.ProviderType))
            && !hasValidGitLabToken)
        {
            throw new InvalidOperationException(
                "GitLabWebhook.Token must be non-blank printable US-ASCII (0x20 through 0x7E) with no leading or trailing " +
                "whitespace when registering a GitLab webhook provider. " +
                "Set it through UseGitLabWebhookProvider(options => options.Token = ...) or ModuleGitOption.");
        }

        return new GitWebhookRouteTable(routes);
    }

    public static void ValidateServices(IReadOnlyList<ServiceDescriptor> descriptors)
    {
        if (descriptors.Any(static descriptor => descriptor.ServiceType == typeof(IGitWebhookProvider) && !descriptor.IsKeyedService))
        {
            throw new InvalidOperationException(
                "Unkeyed IGitWebhookProvider registrations are not supported. Register webhook providers through the ModuleGit " +
                "registration extensions UseGitHubWebhookProvider, UseGitLabWebhookProvider, or AddWebhookProvider.");
        }
    }
}
