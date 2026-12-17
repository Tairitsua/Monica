using System.Reflection;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Models;
using Monica.WebApi.ApplicationEndpoints;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class OpenApiXmlDocumentationTransformer(OpenApiXmlDocumentation documentation, bool includeOperationGroup)
    : IOpenApiOperationTransformer, IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var plan = metadata.OfType<ApplicationEndpointPlan>().LastOrDefault();
        var methods = plan is null
            ? new[] { metadata.OfType<MethodInfo>().LastOrDefault() }
            : [plan.Operation.Binding?.Method, plan.Operation.ContractMethod];
        var members = methods.OfType<MethodInfo>().Distinct().Select(documentation.Find).OfType<XElement>().ToArray();
        operation.Summary ??= ElementText("summary");
        operation.Description ??= ElementText("remarks");

        if (includeOperationGroup && plan?.Operation.Binding?.ImplementationType is { } implementation &&
            operation.Tags is { } tags && documentation.Summary(implementation) is { } groupSummary)
        {
            foreach (var tag in tags)
            {
                var definition = context.Document?.Tags?.FirstOrDefault(candidate => candidate.Name == tag.Reference.Id);
                if (definition is not null) definition.Description ??= groupSummary;
            }
        }

        if (plan is not null)
        {
            foreach (var scalar in plan.Input.Scalars)
                DescribeParameter(scalar.Name, ParameterText(scalar.Name), scalar.Source == OperationParameterSource.Route
                    ? ParameterLocation.Path : ParameterLocation.Query);
            if (plan.Input.Payload is { Source: OperationParameterSource.QueryObject })
            {
                foreach (var field in plan.Input.Fields)
                    DescribeParameter(field.Property.Name, documentation.Summary(field.Member), ParameterLocation.Query);
            }
            if (plan.Input.Payload is { } payload && operation.RequestBody is OpenApiRequestBody body)
                body.Description ??= ParameterText(payload.Name);
        }
        else
        {
            foreach (var description in context.Description.ParameterDescriptions)
            {
                var property = description.ModelMetadata?.ContainerType?.GetProperty(description.ModelMetadata.PropertyName!);
                var parameterName = description.ParameterDescriptor?.Name ?? description.Name;
                var text = property is null ? ParameterText(parameterName) : documentation.Summary(property);
                if (description.Source == BindingSource.Body && operation.RequestBody is OpenApiRequestBody body)
                    body.Description ??= text;
                else
                    DescribeParameter(description.Name, text);
            }
        }

        var responseDescriptions = members.Reverse().SelectMany(member => member.Elements("response"));
        foreach (var response in responseDescriptions)
        {
            if ((string?)response.Attribute("code") is { } code &&
                operation.Responses?.TryGetValue(code, out var value) == true && value is OpenApiResponse concrete &&
                OpenApiXmlDocumentation.Text(response) is { } description)
                concrete.Description = description;
        }

        return Task.CompletedTask;

        string? ElementText(string name) => members.Select(member => OpenApiXmlDocumentation.Text(member.Element(name)))
            .FirstOrDefault(text => text is not null);

        string? ParameterText(string name) => members.SelectMany(member => member.Elements("param"))
            .Where(element => string.Equals((string?)element.Attribute("name"), name, StringComparison.OrdinalIgnoreCase))
            .Select(OpenApiXmlDocumentation.Text).FirstOrDefault(text => text is not null);

        void DescribeParameter(string name, string? text, ParameterLocation? location = null)
        {
            if (text is not null && operation.Parameters?.FirstOrDefault(parameter =>
                (location is null || parameter.In == location) &&
                string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase)) is OpenApiParameter parameter)
                parameter.Description ??= text;
        }
    }

    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        AppendSummary(documentation.Summary(type));
        if (context.JsonPropertyInfo?.AttributeProvider is MemberInfo member &&
            documentation.Summary(member) is { } propertySummary)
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
