using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.WebApi.ApplicationEndpoints;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class ResultEnvelopeOperationTransformer : IOpenApiOperationTransformer
{
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<ApplicationOperationEndpointMetadata>().Any() &&
            !context.Description.SupportedResponseTypes.Any(response =>
            response.StatusCode is 200 or 201 && response.Type is not null &&
            typeof(IResultEnvelope).IsAssignableFrom(response.Type))) return;
        var errorEnvelope = await OpenApiSchemaComponentHelper.GetOrCreateAsync(context.Document!, context.ApplicationServices,
            context.DocumentName, typeof(Result),
            () => context.GetOrCreateSchemaAsync(typeof(Result), cancellationToken: cancellationToken));
        operation.Responses ??= new OpenApiResponses();
        foreach (var status in new[] { 400, 401, 403, 404, 409, 413, 415, 429, 500, 502, 503, 504 })
        {
            operation.Responses.TryAdd(status.ToString(), new OpenApiResponse
            {
                Description = "Monica error envelope. Numeric application statuses retain their documented HTTP mapping.",
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = errorEnvelope }
                }
            });
        }
    }
}
