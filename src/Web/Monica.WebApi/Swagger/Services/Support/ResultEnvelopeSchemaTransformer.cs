using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Modules;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class ResultEnvelopeSchemaTransformer(
    IOptions<ModuleResultEnvelopeOption> options,
    IJsonSerializerOptionsProvider serializer) : IOpenApiSchemaTransformer
{
    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var type = context.JsonTypeInfo.Type;
        var jsonOptions = serializer.SerializerOptions;
        if (type == typeof(ResultError))
        {
            schema.Required = new HashSet<string>(new[] { nameof(ResultError.Code), nameof(ResultError.TraceId) }
                .Select(name => jsonOptions.PropertyNamingPolicy?.ConvertName(name) ?? name));
            return;
        }
        if (!typeof(IResultEnvelope).IsAssignableFrom(type)) return;
        schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
        foreach (var property in jsonOptions.GetTypeInfo(type).Properties)
        {
            if (property.AttributeProvider is not MemberInfo member ||
                member.Name is not (nameof(Result.Status) or nameof(Result.Message) or nameof(Result.Metadata) or "Data")) continue;
            var originalName = member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ??
                jsonOptions.PropertyNamingPolicy?.ConvertName(member.Name) ?? member.Name;
            if (originalName == property.Name || !schema.Properties.Remove(originalName, out var propertySchema)) continue;
            schema.Properties[property.Name] = propertySchema;
            if (schema.Required?.Remove(originalName) == true) schema.Required.Add(property.Name);
        }

        var error = await OpenApiSchemaComponentHelper.GetOrCreateAsync(context.Document!, context.ApplicationServices,
            context.DocumentName, typeof(ResultError),
            () => context.GetOrCreateSchemaAsync(typeof(ResultError), cancellationToken: cancellationToken));

        schema.Properties[options.Value.FieldNames.GetMetadataPropertyName(jsonOptions)] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object | JsonSchemaType.Null,
            AdditionalPropertiesAllowed = true,
            Description = "Public application metadata. The reserved error member has one typed shape.",
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                // Native path generation resolves componentized schemas after running schema transformers.
                ["error"] = error is OpenApiSchemaReference reference ? reference.Target! : error
            }
        };
    }
}
