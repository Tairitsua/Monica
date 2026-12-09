using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Monica.WebApi.Swagger.Abstractions;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class SwaggerDocumentProvider(IServiceProvider services, IReadOnlyList<string> documentNames)
    : ISwaggerDocumentProvider
{
    public IReadOnlyList<string> DocumentNames => documentNames;

    public Task<OpenApiDocument> GetDocumentAsync(string documentName, CancellationToken cancellationToken = default)
    {
        var name = documentNames.FirstOrDefault(name => name.Equals(documentName, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Unknown OpenAPI document '{documentName}'. Registered documents: {string.Join(", ", documentNames)}.");
        return services.GetRequiredKeyedService<IOpenApiDocumentProvider>(name.ToLowerInvariant())
            .GetOpenApiDocumentAsync(cancellationToken);
    }
}
