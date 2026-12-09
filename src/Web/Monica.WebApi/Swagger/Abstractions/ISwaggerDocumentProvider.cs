using Microsoft.OpenApi;

namespace Monica.WebApi.Swagger.Abstractions;

/// <summary>Provides the host's registered OpenAPI documents without an HTTP request.</summary>
public interface ISwaggerDocumentProvider
{
    /// <summary>Gets the canonical names of every registered document.</summary>
    IReadOnlyList<string> DocumentNames { get; }

    /// <summary>Generates a document by case-insensitive name. Request-specific server URLs require the HTTP endpoint.</summary>
    /// <exception cref="KeyNotFoundException">The name does not identify a registered document.</exception>
    Task<OpenApiDocument> GetDocumentAsync(string documentName, CancellationToken cancellationToken = default);
}
