using Monica.WebApi.Swagger.Services.Support;

namespace Monica.WebApi.Swagger.Models;

/// <summary>Configures the standalone Monica OpenAPI Explorer.</summary>
public sealed class SwaggerUiOptions
{
    /// <summary>UI path relative to the application root. Defaults to swagger; empty exposes the UI at the root.</summary>
    public string RoutePrefix { get; set; } = "swagger";

    /// <summary>HTML-encoded browser page title. Defaults to Swagger UI.</summary>
    public string DocumentTitle { get; set; } = "Swagger UI";

    /// <summary>Trusted host-owned HTML inserted into the index head. Defaults to empty.</summary>
    public string HeadContent { get; set; } = string.Empty;

    /// <summary>Ordered document URLs and display names.</summary>
    public IList<SwaggerUiEndpoint> Endpoints { get; } = [];

    /// <summary>Creates a fresh index template stream per request, owned and disposed by the middleware.</summary>
    public Func<Stream> IndexStream { get; set; } = SwaggerUiMiddleware.OpenIndexStream;

    /// <summary>Optional public cache lifetime for index responses. Defaults to no explicit cache header.</summary>
    public TimeSpan? CacheLifetime { get; set; }

    /// <summary>Retains authorization for this browser tab in session storage. Defaults to in-memory storage only.</summary>
    public bool PersistAuthorization { get; set; }

    /// <summary>Appends a document destination without altering the supplied URL.</summary>
    public void SwaggerEndpoint(string url, string name) => Endpoints.Add(new SwaggerUiEndpoint { Url = url, Name = name });
}
