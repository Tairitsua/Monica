using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;

namespace Monica.UI.Hosting;

/// <summary>Checks the final HTTP route set once all modules have contributed endpoints.</summary>
internal sealed class DocumentEndpoints(EndpointDataSource source) : IStartupFilter
{
    internal Endpoint NotFound { get; private set; } = null!;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        // Minimal hosts can populate the composite endpoint source while building the request pipeline.
        // Read it after mapping completes and before the server accepts its first request.
        next(app);
        NotFound = ValidateRoutes();
    };

    internal Endpoint ValidateRoutes()
    {
        Endpoint? notFound = null;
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
                notFound = endpoint;
        }

        return notFound ?? throw new InvalidOperationException("The UI host has no enabled not-found page.");
    }
}
