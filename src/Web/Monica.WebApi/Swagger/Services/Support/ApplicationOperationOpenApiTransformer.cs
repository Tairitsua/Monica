using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Monica.Application;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.ModelQuery.Abstractions;
using Monica.ApplicationModel.ModelQuery.Models;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.WebApi.ApplicationEndpoints;

namespace Monica.WebApi.Swagger.Services.Support;

internal sealed class ApplicationOperationOpenApiTransformer : IOpenApiOperationTransformer
{
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<ApplicationEndpointPlan>().LastOrDefault() is not { } plan)
            return;

        operation.OperationId = plan.Binding.TransportBindingId;
        operation.Parameters ??= [];
        foreach (var scalar in plan.Input.Scalars)
        {
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = scalar.RouteName ?? scalar.Name,
                In = scalar.RouteName is null ? ParameterLocation.Query : ParameterLocation.Path,
                Required = scalar.RouteName is not null || scalar.Required,
                Schema = await SchemaAsync(context, scalar.Type, cancellationToken)
            });
        }

        foreach (var field in plan.Input.Fields)
        {
            if (field.RouteName is null && plan.Input.Binding != ApiRequestBinding.Query) continue;
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = field.RouteName ?? field.Property.Name,
                In = field.RouteName is null ? ParameterLocation.Query : ParameterLocation.Path,
                Required = field.RouteName is not null || field.Required,
                Schema = await SchemaAsync(context, field.Property.PropertyType, cancellationToken)
            });
        }

        if (plan.Input.Payload is { } payload)
        {
            if (plan.Input.Binding == ApiRequestBinding.Body)
                operation.RequestBody = await JsonBodyAsync(plan.Input, payload, context, cancellationToken);
            else if (plan.Input.Binding == ApiRequestBinding.Form)
                operation.RequestBody = await FormBodyAsync(plan.Input, payload, context, cancellationToken);
        }

        operation.Responses ??= new OpenApiResponses();
        if (plan.ResponseType == typeof(Result<FileDownload>))
        {
            operation.Responses["200"] = Response("File attachment.", "application/octet-stream", Binary());
            operation.Responses["201"] = Response("Created file attachment.", "application/octet-stream", Binary());
        }
        else if (!typeof(IResult).IsAssignableFrom(plan.ResponseType))
        {
            var item = plan.DeclarationMetadata.OfType<CollectionResponseAttribute>().LastOrDefault()?.ElementType;
            var schema = await SuccessSchemaAsync(plan, item, context, cancellationToken);
            operation.Responses["200"] = Response("Success.", "application/json", schema);
            if (!plan.IsStream)
                operation.Responses["201"] = Response("Created.", "application/json", schema);
        }
    }

    private static async Task<IOpenApiSchema> SuccessSchemaAsync(ApplicationEndpointPlan plan, Type? item,
        OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var type = plan.ResponseType;
        if (item is null) return await SchemaAsync(context, type, cancellationToken);

        var page = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Result<>) &&
            type.GetGenericArguments()[0] is { IsGenericType: true } data &&
            data.GetGenericTypeDefinition() == typeof(Page<>);
        if ((!page && !plan.IsStream) || plan.Input.Payload is not { } payload ||
            !typeof(IFieldSelectionRequest).IsAssignableFrom(payload.Type))
            return await SchemaAsync(context, ApplyCollectionElement(type, item), cancellationToken);

        var row = await SchemaAsync(context, item, cancellationToken);
        var selectedCollection = new OpenApiSchema
        {
            Type = JsonSchemaType.Array,
            Items = new OpenApiSchema
            {
                AnyOf =
                [
                    row,
                    new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        AdditionalPropertiesAllowed = true,
                        Description = "The entity properties requested through field selection."
                    }
                ]
            }
        };
        if (plan.IsStream) return selectedCollection;

        // Keep the shared result component reusable for endpoints that return the full page.
        var services = context.ApplicationServices;
        var json = services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var names = services.GetRequiredService<IOptions<ModuleResultEnvelopeOption>>().Value.FieldNames;
        var dataName = names.GetDataPropertyName(json);
        var itemsName = json.PropertyNamingPolicy?.ConvertName(nameof(Page<object>.Items)) ?? nameof(Page<object>.Items);
        return new OpenApiSchema
        {
            AllOf = [await SchemaAsync(context, type, cancellationToken)],
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                [dataName] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object | JsonSchemaType.Null,
                    Properties = new Dictionary<string, IOpenApiSchema> { [itemsName] = selectedCollection }
                }
            }
        };
    }

    private static async Task<OpenApiRequestBody> JsonBodyAsync(OperationInputPlan plan, OperationInputPlan.Argument payload,
        OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var routeFields = plan.Fields.Where(field => field.RouteName is not null).ToArray();
        IOpenApiSchema schema;
        if (routeFields.Length == 0)
        {
            schema = await SchemaAsync(context, payload.Type, cancellationToken);
        }
        else
        {
            var body = await context.GetOrCreateSchemaAsync(payload.Type, cancellationToken: cancellationToken);
            foreach (var field in routeFields)
            {
                body.Properties?.Remove(field.Property.Name);
                body.Required?.Remove(field.Property.Name);
            }
            // The transport's body projection omits route-owned properties of the shared CLR DTO.
            body.Metadata?.Remove("x-schema-id");
            schema = await OpenApiSchemaComponentHelper.GetOrCreateAsync(context.Document!, null, () => Task.FromResult(body));
        }
        return new OpenApiRequestBody
        {
            Required = payload.Required && (plan.Fields.Count == 0 || routeFields.Length < plan.Fields.Count),
            Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new() { Schema = schema } }
        };
    }

    private static async Task<OpenApiRequestBody> FormBodyAsync(OperationInputPlan plan, OperationInputPlan.Argument payload,
        OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var properties = new Dictionary<string, IOpenApiSchema>();
        var required = new HashSet<string>();
        var hasFiles = OperationInputPlan.IsFile(payload.Type);
        if (hasFiles)
        {
            properties[payload.Name] = FileSchema(payload.Type);
            if (payload.Required) required.Add(payload.Name);
        }
        else
        {
            foreach (var field in plan.Fields.Where(field => field.RouteName is null))
            {
                var type = field.Property.PropertyType;
                var isFile = OperationInputPlan.IsFile(type);
                hasFiles |= isFile;
                properties[field.FormName] = isFile ? FileSchema(type) : await SchemaAsync(context, type, cancellationToken);
                if (field.Required) required.Add(field.FormName);
            }
        }

        var schema = new OpenApiSchema { Type = JsonSchemaType.Object, Properties = properties, Required = required };
        var content = new Dictionary<string, OpenApiMediaType>
        {
            ["multipart/form-data"] = new() { Schema = schema }
        };
        if (!hasFiles) content["application/x-www-form-urlencoded"] = new() { Schema = schema };
        return new OpenApiRequestBody { Required = payload.Required, Content = content };
    }

    private static OpenApiSchema Binary() => new() { Type = JsonSchemaType.String, Format = "binary" };

    private static IOpenApiSchema FileSchema(Type type) => type == typeof(IFormFile)
        ? Binary()
        : new OpenApiSchema { Type = JsonSchemaType.Array, Items = Binary() };

    private static OpenApiResponse Response(string description, string contentType, IOpenApiSchema schema) =>
        new()
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType> { [contentType] = new() { Schema = schema } }
        };

    private static Task<IOpenApiSchema> SchemaAsync(OpenApiOperationTransformerContext context, Type type,
        CancellationToken cancellationToken) =>
        OpenApiSchemaComponentHelper.GetOrCreateAsync(context.Document!, context.ApplicationServices,
            context.DocumentName, type, () => context.GetOrCreateSchemaAsync(type, cancellationToken: cancellationToken));

    private static Type ApplyCollectionElement(Type type, Type element)
    {
        if (type == typeof(object)) return element;
        if (type.IsArray) return ApplyCollectionElement(type.GetElementType()!, element).MakeArrayType();
        return type.IsGenericType
            ? type.GetGenericTypeDefinition().MakeGenericType(type.GetGenericArguments()
                .Select(argument => ApplyCollectionElement(argument, element)).ToArray())
            : type;
    }
}
