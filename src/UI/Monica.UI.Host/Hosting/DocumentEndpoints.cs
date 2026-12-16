using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;

namespace Monica.UI.Hosting;

/// <summary>Checks the final HTTP route set once all modules have contributed endpoints.</summary>
internal sealed class DocumentEndpoints(EndpointDataSource source) : IHostedService
{
    internal Endpoint NotFound { get; private set; } = null!;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var pages = new Dictionary<string, RouteEndpoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            if (endpoint.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true)
                continue;

            var type = endpoint.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type;
            if (type is null && endpoint.Metadata.GetMetadata<ShellRouteRedirect>() is null)
                continue;

            var route = "/" + endpoint.RoutePattern.RawText?.Trim('/');
            if (!pages.TryAdd(route, endpoint))
                throw new InvalidOperationException(
                    $"UI route '{route}' belongs to both '{pages[route].DisplayName}' and '{endpoint.DisplayName}'.");
            if (type == typeof(NotFoundPage))
                NotFound = endpoint;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
