using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Logging;
using Monica.WebApi.Swagger.Services.Support;

namespace Monica.WebApi.Swagger.Extensions;

/// <summary>Applies runtime XML documentation to first-party OpenAPI generation.</summary>
public static class OpenApiXmlDocumentationExtensions
{
    /// <summary>Loads XML documentation and expands explicit inheritdoc references within the selected files.</summary>
    /// <param name="options">The document's OpenAPI options.</param>
    /// <param name="xmlFilePaths">The XML documentation files to load.</param>
    /// <param name="includeOperationGroupXmlComments">Whether operation group summaries describe operation tags.</param>
    /// <param name="logger">Optional logger for unreadable documentation files.</param>
    /// <param name="resolveInheritDoc">Whether to resolve explicit inheritdoc references; defaults to true.</param>
    public static void IncludeXmlCommentsWithInheritDoc(
        this OpenApiOptions options,
        IEnumerable<string> xmlFilePaths,
        bool includeOperationGroupXmlComments = false,
        ILogger? logger = null,
        bool resolveInheritDoc = true) =>
        options.IncludeXmlDocumentation(OpenApiXmlDocumentation.Load(xmlFilePaths, resolveInheritDoc, logger),
            includeOperationGroupXmlComments);

    internal static void IncludeXmlDocumentation(this OpenApiOptions options, OpenApiXmlDocumentation documentation,
        bool includeOperationGroupXmlComments)
    {
        var transformer = new OpenApiXmlDocumentationTransformer(documentation, includeOperationGroupXmlComments);
        options.AddOperationTransformer(transformer);
        options.AddSchemaTransformer(transformer);
    }
}
