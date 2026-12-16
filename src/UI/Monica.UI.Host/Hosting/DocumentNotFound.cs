using Microsoft.AspNetCore.Http;

namespace Monica.UI.Hosting;

internal static class DocumentNotFound
{
    internal static bool IsNavigation(HttpContext context, int? endpointPort, IReadOnlyList<PathString> exclusions)
    {
        var request = context.Request;
        if (!HttpMethods.IsGet(request.Method) || context.GetEndpoint() is not null ||
            (endpointPort is int port && context.Connection.LocalPort != port))
            return false;

        var destination = request.Headers["Sec-Fetch-Dest"].ToString();
        if (destination.Length != 0 && destination is not ("document" or "iframe"))
            return false;

        if (exclusions.Any(prefix => request.Path.StartsWithSegments(prefix)))
            return false;

        // Document segments may contain dots. Exclude files, not every path with a dotted segment.
        var extension = Path.GetExtension(request.Path.Value)?.ToLowerInvariant();
        if (extension is ".js" or ".mjs" or ".css" or ".map" or ".json" or ".xml" or ".wasm" or
            ".ico" or ".png" or ".jpg" or ".jpeg" or ".gif" or ".svg" or ".webp" or ".woff" or ".woff2")
            return false;

        return request.GetTypedHeaders().Accept?.Any(value =>
            value.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) && value.Quality != 0) == true;
    }
}
