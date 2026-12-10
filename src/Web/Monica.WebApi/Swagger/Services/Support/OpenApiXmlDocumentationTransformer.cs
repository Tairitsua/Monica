using System.Reflection;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class OpenApiXmlDocumentationTransformer(OpenApiXmlDocumentation documentation, bool includeController)
    : IOpenApiOperationTransformer, IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var action = context.Description.ActionDescriptor as ControllerActionDescriptor;
        var method = action?.MethodInfo ?? context.Description.ActionDescriptor.EndpointMetadata.OfType<MethodInfo>().LastOrDefault();
        var member = method is null ? null : documentation.Find(method);
        operation.Summary ??= OpenApiXmlDocumentation.Text(member?.Element("summary"));
        operation.Description ??= OpenApiXmlDocumentation.Text(member?.Element("remarks"));

        if (includeController && action is not null && operation.Tags is { } tags &&
            OpenApiXmlDocumentation.Text(documentation.Find(action.ControllerTypeInfo)?.Element("summary")) is { } controllerSummary)
        {
            foreach (var tag in tags)
            {
                var definition = context.Document?.Tags?.FirstOrDefault(t => t.Name == tag.Reference.Id);
                if (definition is not null) definition.Description ??= controllerSummary;
            }
        }

        foreach (var description in context.Description.ParameterDescriptions)
        {
            var property = description.ModelMetadata?.ContainerType?.GetProperty(description.ModelMetadata.PropertyName!);
            var parameterName = description.ParameterDescriptor?.Name ?? description.Name;
            var text = OpenApiXmlDocumentation.Text(property is null
                ? member?.Elements("param").FirstOrDefault(element =>
                    string.Equals((string?)element.Attribute("name"), parameterName, StringComparison.OrdinalIgnoreCase))
                : documentation.Find(property)?.Element("summary"));
            if (text is null) continue;
            if (description.Source == BindingSource.Body && operation.RequestBody is OpenApiRequestBody body)
                body.Description ??= text;
            else if (operation.Parameters?.FirstOrDefault(p =>
                string.Equals(p.Name, description.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, parameterName, StringComparison.OrdinalIgnoreCase)) is OpenApiParameter parameter)
                parameter.Description ??= text;
        }

        foreach (var response in member?.Elements("response") ?? [])
        {
            if ((string?)response.Attribute("code") is { } code &&
                operation.Responses?.TryGetValue(code, out var value) == true && value is OpenApiResponse concrete &&
                OpenApiXmlDocumentation.Text(response) is { } description)
                concrete.Description = description;
        }
        return Task.CompletedTask;
    }

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        AppendSummary(OpenApiXmlDocumentation.Text(documentation.Find(type)?.Element("summary")));
        if (context.JsonPropertyInfo?.AttributeProvider is MemberInfo member &&
            OpenApiXmlDocumentation.Text(documentation.Find(member)?.Element("summary")) is { } propertySummary)
        {
            // A component's type description is shared; property-specific text belongs to its reference.
            if (schema.Metadata?.TryGetValue("x-schema-id", out var id) == true && id is string { Length: > 0 })
                schema.Metadata["x-ref-description"] = propertySummary;
            else AppendSummary(propertySummary);
        }
        return Task.CompletedTask;

        void AppendSummary(string? summary)
        {
            if (summary is null || schema.Description?.Contains(summary, StringComparison.Ordinal) == true) return;
            schema.Description = string.IsNullOrEmpty(schema.Description) ? summary : $"{summary}\n\n{schema.Description}";
        }
    }
}
