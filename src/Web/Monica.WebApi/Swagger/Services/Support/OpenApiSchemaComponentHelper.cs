using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>Shares schema components between operation transformers within a single OpenAPI document.</summary>
public static class OpenApiSchemaComponentHelper
{
    /// <summary>Reuses the document's schema ID or registers a new schema and its nested components.</summary>
    /// <remarks>Pass the document, application services and document name from the active transformer context.</remarks>
    public static async Task<IOpenApiSchema> GetOrCreateAsync(OpenApiDocument document, IServiceProvider services,
        string documentName, Type type, Func<Task<OpenApiSchema>> createSchema)
    {
        var serializer = services.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions;
        var options = services.GetRequiredService<IOptionsMonitor<OpenApiOptions>>().Get(documentName);
        var id = options.CreateSchemaReferenceId(serializer.GetTypeInfo(type));
        return await GetOrCreateAsync(document, id, createSchema);
    }

    internal static async Task<IOpenApiSchema> GetOrCreateAsync(OpenApiDocument document,
        string? id, Func<Task<OpenApiSchema>> createSchema)
    {
        if (id is not null && document.Components?.Schemas?.ContainsKey(id) == true)
            return new OpenApiSchemaReference(id, document);
        return RegisterSchema(document, await createSchema(), id);
    }

    // GetOrCreateSchemaAsync returns an unresolved schema tree. Retain the first-party schema IDs
    // while registering its nested components through the public document model.
    private static IOpenApiSchema RegisterSchema(OpenApiDocument document, IOpenApiSchema schema,
        string? id = null, string? baseId = null)
    {
        if (schema is not OpenApiSchema concrete) return schema;
        if (id is null && concrete.Metadata?.TryGetValue("x-schema-id", out var value) == true &&
            value is string { Length: > 0 } nestedId)
            id = baseId + nestedId;

        if (id is not null && document.Components?.Schemas?.ContainsKey(id) == true)
            return CreateReference(id);
        if (id is not null) document.AddComponent(id, concrete);

        if (concrete.Properties is { } properties)
        {
            foreach (var (name, property) in properties.ToArray())
            {
                var reference = RegisterSchema(document, property);
                properties[name] = (property as OpenApiSchema)?.Metadata?.TryGetValue("x-is-nullable-property", out var nullable) == true &&
                    nullable is true
                    ? new OpenApiSchema { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, reference] }
                    : reference;
            }
        }
        if (concrete.Items is { } items) concrete.Items = RegisterSchema(document, items);
        if (concrete.AdditionalProperties is { } additional) concrete.AdditionalProperties = RegisterSchema(document, additional);
        if (concrete.Not is { } not) concrete.Not = RegisterSchema(document, not);
        RegisterList(concrete.AllOf);
        RegisterList(concrete.OneOf);
        RegisterList(concrete.AnyOf, id);
        return id is null ? concrete : CreateReference(id);

        OpenApiSchemaReference CreateReference(string schemaId)
        {
            var reference = new OpenApiSchemaReference(schemaId, document);
            if (concrete.Metadata?.TryGetValue("x-ref-description", out var description) == true)
                reference.Description = description as string;
            return reference;
        }

        void RegisterList(IList<IOpenApiSchema>? list, string? prefix = null)
        {
            if (list is null) return;
            for (var index = 0; index < list.Count; index++)
                list[index] = RegisterSchema(document, list[index], baseId: prefix);
        }
    }
}
