using System.Reflection;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.OpenApi;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>
/// Adds enum metadata extensions and enriched descriptions to Swagger schemas.
/// </summary>
internal sealed class SwaggerEnumSchemaTransformer(
    SwaggerEnumDocumentationOptions options,
    Func<FieldInfo, string?>? findSummaryXml) : IOpenApiSchemaTransformer
{
    private const string X_ENUM_NAMES = "x-enumNames";
    private const string X_ENUM_DESCRIPTIONS = "x-enumDescriptions";
    private readonly SwaggerEnumDescriptionBuilder _builder = new(
        options.DescriptionSource, findSummaryXml, options.IncludeDescriptions);

    public Task TransformAsync(OpenApiSchema concreteSchema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var enumType = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        if (!enumType.IsEnum)
        {
            return Task.CompletedTask;
        }

        var (names, descriptions, enumDescription) = _builder.Build(enumType);
        concreteSchema.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        concreteSchema.Extensions[X_ENUM_NAMES] = new JsonNodeExtension(names);
        if (descriptions is not null)
            concreteSchema.Extensions[X_ENUM_DESCRIPTIONS] = new JsonNodeExtension(descriptions);
        else
            concreteSchema.Extensions.Remove(X_ENUM_DESCRIPTIONS);

        if (string.IsNullOrEmpty(concreteSchema.Description))
        {
            concreteSchema.Description = enumDescription;
            return Task.CompletedTask;
        }

        if (!concreteSchema.Description.Contains(enumDescription, StringComparison.Ordinal))
        {
            concreteSchema.Description = $"{concreteSchema.Description}\n\n{enumDescription}";
        }
        return Task.CompletedTask;
    }
}
