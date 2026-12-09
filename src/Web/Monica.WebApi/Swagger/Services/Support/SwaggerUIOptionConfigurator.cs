using Monica.Modules;
using Monica.Core;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>
/// Applies Monica's shared Swagger UI configuration.
/// </summary>
internal static class SwaggerUIOptionConfigurator
{
    public static void Configure(
        SwaggerUiOptions options,
        ModuleSwaggerOption option,
        IReadOnlyList<SwaggerOpenApiDocument> documents,
        IMonicaApplicationOptions application)
    {
        var defaults = new List<(SwaggerUiEndpoint Endpoint, string OriginalUrl, string DocumentName)>();
        foreach (var document in documents)
        {
            var url = $"/swagger/{document.Name}/swagger.json";
            options.SwaggerEndpoint(
                url,
                $"{document.Info.Title} {document.Info.Version}");
            defaults.Add((options.Endpoints.Last(), url, document.Name));
        }

        options.DocumentTitle = application.ResolveAppName(option.AppName, "Swagger UI");
        options.RoutePrefix = option.RoutePrefix;

        option.ExtendSwaggerUIAction?.Invoke(options);

        // The host extension may change RoutePrefix or replace document endpoints. Only rebase Monica's
        // original endpoints that the host retained without changing their URL.
        var retainedEndpoints = options.Endpoints.ToHashSet();
        foreach (var (endpoint, originalUrl, documentName) in defaults)
        {
            if (retainedEndpoints.Contains(endpoint) && endpoint.Url == originalUrl)
            {
                endpoint.Url = GetRelativeDocumentUrl(options.RoutePrefix, documentName);
            }
        }
    }

    private static string GetRelativeDocumentUrl(string routePrefix, string documentName)
    {
        var depth = routePrefix.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
        var parent = depth == 0 ? "./" : string.Concat(Enumerable.Repeat("../", depth));
        return $"{parent}swagger/{Uri.EscapeDataString(documentName)}/swagger.json";
    }
}
