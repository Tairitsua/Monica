using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Monica.WebApi.Swagger.Models;

/// <summary>Extends the host's OpenAPI registration before document names and routing are finalized.</summary>
public sealed class SwaggerOpenApiGenerationBuilder
{
    internal List<SwaggerOpenApiDocument> Documents { get; } = [];
    internal List<Action<OpenApiOptions>> Configurations { get; } = [];
    internal Func<string, ApiDescription, bool>? InclusionPredicate { get; private set; }

    /// <summary>Adds a host-owned document that is not subject to Monica's document ownership rules.</summary>
    /// <remarks>Names must be unique across all documents, ignoring case.</remarks>
    public void AddDocument(string name, OpenApiInfo info, Action<OpenApiOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(info);
        Documents.Add(new SwaggerOpenApiDocument(name.Trim(), info, configure));
    }

    /// <summary>Registers an options contribution for every document, including host-owned documents.</summary>
    /// <remarks>Monica publishes OpenAPI 3.0; contributions do not change the specification version.</remarks>
    public void ConfigureOptions(Action<OpenApiOptions> configure) => Configurations.Add(configure);

    /// <summary>Replaces the host inclusion predicate. It may narrow, but not broaden, Monica-owned document routing.</summary>
    public void DocInclusionPredicate(Func<string, ApiDescription, bool> predicate) => InclusionPredicate = predicate;
}

internal sealed record SwaggerOpenApiDocument(string Name, OpenApiInfo Info, Action<OpenApiOptions>? Configure = null);
