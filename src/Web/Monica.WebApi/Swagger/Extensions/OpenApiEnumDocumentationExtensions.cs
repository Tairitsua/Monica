using System.Reflection;
using System.Xml.XPath;
using Microsoft.AspNetCore.OpenApi;
using Monica.Core.XmlDocumentation;
using Monica.WebApi.Swagger.Models;
using Monica.WebApi.Swagger.Services.Support;

namespace Monica.WebApi.Swagger.Extensions;

/// <summary>
/// Extension methods for enriching Swagger enum schemas with names and descriptions.
/// </summary>
public static class OpenApiEnumDocumentationExtensions
{
    /// <summary>
    /// Adds enum documentation support to Swagger, including <c>x-enumNames</c> and optional
    /// description metadata derived from attributes or XML comments.
    /// </summary>
    /// <param name="options">The Swagger generator options.</param>
    /// <param name="configure">Optional customization for enum documentation behavior.</param>
    public static void AddEnumDocumentation(
        this OpenApiOptions options,
        Action<SwaggerEnumDocumentationOptions>? configure = null)
    {
        var documentationOptions = new SwaggerEnumDocumentationOptions();
        configure?.Invoke(documentationOptions);

        var findSummaryXml = IndexSummaries(documentationOptions);
        options.AddSchemaTransformer(new SwaggerEnumSchemaTransformer(documentationOptions, findSummaryXml));
    }

    private static Func<FieldInfo, string?>? IndexSummaries(SwaggerEnumDocumentationOptions options)
    {
        if (options.DescriptionSource == ESwaggerEnumDescriptionSource.DescriptionAttribute ||
            options.XmlNavigators is not { Count: > 0 } navigators)
            return null;

        var summaries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var navigator in navigators)
        {
            foreach (XPathNavigator member in navigator.Select("/doc/members/member[starts-with(@name, 'F:')]"))
            {
                var summary = member.SelectSingleNode("summary")?.InnerXml;
                if (!string.IsNullOrWhiteSpace(summary))
                    summaries.TryAdd(member.GetAttribute("name", ""), summary);
            }
        }

        return field => summaries.GetValueOrDefault(XmlDocumentationMemberId.GetId(field));
    }
}
