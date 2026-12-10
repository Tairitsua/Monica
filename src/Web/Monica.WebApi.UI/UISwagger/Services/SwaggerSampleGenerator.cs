using System.Text.Json;
using System.Text.Json.Nodes;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Builds repeatable, finite sample JSON from projected schema contracts.</summary>
public static class SwaggerSampleGenerator
{
    private static readonly JsonSerializerOptions JSON_OPTIONS = new() { WriteIndented = true };

    /// <summary>Uses explicit media examples before schema examples, defaults and generated values.</summary>
    public static string Generate(SwaggerSchemaModel schema, string? explicitExample = null) =>
        (explicitExample is null ? Create(schema) : JsonNode.Parse(explicitExample))?.ToJsonString(JSON_OPTIONS) ?? "null";

    private static JsonNode? Create(SwaggerSchemaModel schema)
    {
        if ((schema.ExampleJson ?? schema.DefaultJson ?? schema.EnumValues.FirstOrDefault()?.Json) is { } explicitJson)
            return JsonNode.Parse(explicitJson);
        if (schema.IsCircularReference) return null;

        if (schema.OneOf.Concat(schema.AnyOf).FirstOrDefault(item => item.Type != "null") is { } variant)
            return Create(variant);
        if (schema.AllOf.Length > 0 && schema.Type is not ("object" or "any") && schema.Properties.Length == 0)
            return Create(schema.AllOf[0]);
        if (schema.AllOf.Length > 0 || schema.Type == "object" || schema.Properties.Length > 0 || schema.AdditionalProperties is not null)
        {
            var result = new JsonObject();
            foreach (var property in schema.AllOf.Select(Create).OfType<JsonObject>().SelectMany(obj => obj))
                result[property.Key] = property.Value?.DeepClone();
            foreach (var property in schema.Properties)
                result[property.Name] = Create(property.Schema);
            if (result.Count == 0 && schema.AdditionalProperties is { } additional)
                result["key"] = Create(additional);
            return result;
        }
        return schema.Type switch
        {
            "array" => new JsonArray(Create(schema.Items ?? new SwaggerSchemaModel())),
            "integer" or "number" => decimal.TryParse(schema.Minimum, System.Globalization.CultureInfo.InvariantCulture, out var minimum)
                ? JsonValue.Create(Math.Max(0, minimum)) : JsonValue.Create(0),
            "boolean" => JsonValue.Create(false),
            "null" => null,
            _ => JsonValue.Create(schema.Format switch
            {
                "uuid" => "00000000-0000-4000-8000-000000000000",
                "date-time" => "2025-01-01T00:00:00Z",
                "date" => "2025-01-01",
                "email" => "user@example.com",
                "uri" or "url" => "https://example.com/",
                "binary" => "",
                _ => "string"
            })
        };
    }
}

