using System.Xml.XPath;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.OpenApi;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

/// <summary>
/// Adds enum metadata extensions and enriched descriptions to Swagger schemas.
/// </summary>
internal sealed class SwaggerEnumSchemaTransformer(
    ESwaggerEnumDescriptionSource descriptionSource,
    IReadOnlyList<XPathNavigator>? xmlNavigators,
    bool includeDescriptions) : IOpenApiSchemaTransformer
{
    private const string XEnumNames = "x-enumNames";
    private const string XEnumDescriptions = "x-enumDescriptions";

    public Task TransformAsync(OpenApiSchema concreteSchema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var enumType = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        if (!enumType.IsEnum)
        {
            return Task.CompletedTask;
        }

        concreteSchema.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        concreteSchema.Extensions[XEnumNames] = new JsonNodeExtension(
            SwaggerEnumDescriptionBuilder.GetEnumNamesArray(enumType));

        if (includeDescriptions)
        {
            concreteSchema.Extensions[XEnumDescriptions] = new JsonNodeExtension(
                SwaggerEnumDescriptionBuilder.GetEnumDescriptionsArray(enumType, descriptionSource, xmlNavigators));
        }
        else
        {
            concreteSchema.Extensions.Remove(XEnumDescriptions);
        }

        var enumDescription = SwaggerEnumDescriptionBuilder.BuildEnumValuesDescription(
            enumType,
            descriptionSource,
            xmlNavigators);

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
