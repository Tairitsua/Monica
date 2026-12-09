using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Monica.Core.JsonSerialization.Converters;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>Describes the wire primitives and named enum values hidden by JSON converters.</summary>
internal sealed class JsonConverterSchemaTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var info = context.JsonTypeInfo;
        var underlying = Nullable.GetUnderlyingType(info.Type);
        var type = underlying ?? info.Type;
        var propertyConverter = context.JsonPropertyInfo?.CustomConverter;
        var converter = propertyConverter ?? (underlying is null ? info.Converter : info.Options.GetConverter(type));
        var nullable = underlying is not null ? JsonSchemaType.Null : (JsonSchemaType)0;

        if (converter is LongToStringJsonConverter)
        {
            schema.Type = JsonSchemaType.String | nullable;
            schema.Format = null;
        }
        else if (converter is DateTimeJsonConverter or NullableDateTimeJsonConverter or PreserveOriginalDateTimeJsonConverter)
        {
            schema.Type = JsonSchemaType.String | nullable;
            schema.Format = "date-time";
        }
        else if (underlying == typeof(Guid) && info.Converter is NullableGuidJsonConverter)
        {
            schema.Type = JsonSchemaType.String | JsonSchemaType.Null;
            schema.Format = "uuid";
        }
        else if (type.IsEnum)
        {
            var enumInfo = info;
            if (propertyConverter is not null)
            {
                var propertyOptions = new JsonSerializerOptions(info.Options);
                propertyOptions.Converters.Insert(0, propertyConverter);
                propertyOptions.MakeReadOnly();
                enumInfo = propertyOptions.GetTypeInfo(info.Type);
                // A property converter can have a different wire shape from the shared enum component.
                schema.Metadata?.Remove("x-schema-id");
                schema.Metadata?.Remove("x-is-nullable-property");
            }
            var values = Enum.GetValues(type).Cast<object>().Select(value =>
                JsonSerializer.SerializeToNode(value, enumInfo)).OfType<JsonNode>().ToList();
            if (values.Count > 0 && values.All(value => value.GetValueKind() == JsonValueKind.String))
            {
                schema.Type = JsonSchemaType.String | nullable;
                schema.Format = null;
                schema.Enum = values;
            }
            else if (values.Count > 0 && values.All(value => value.GetValueKind() == JsonValueKind.Number))
            {
                schema.Type = JsonSchemaType.Integer | nullable;
                schema.Enum = values;
            }
        }
        return Task.CompletedTask;
    }
}
