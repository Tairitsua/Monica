using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.WebApi.Crud.Services.Support;
using Monica.WebApi.Swagger.Services.Support;

namespace Monica.WebApi.Crud.Swagger.Services.Support;

/// <summary>Describes CRUD collection items without modifying components shared by other actions.</summary>
internal sealed class CrudCollectionOperationTransformer(
    IOptions<ModuleResultEnvelopeOption> options,
    IJsonSerializerOptionsProvider serializer) : IOpenApiOperationTransformer
{
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (!context.Description.Properties.TryGetValue(typeof(CrudApiDescriptionProvider.CollectionResponse), out var value) ||
            value is not CrudApiDescriptionProvider.CollectionResponse description ||
            operation.Responses?.TryGetValue("200", out var success) is not true || success.Content is null)
            return;

        var fullRow = await OpenApiSchemaComponentHelper.GetOrCreateAsync(context.Document!, context.ApplicationServices,
            context.DocumentName, description.RowType,
            () => context.GetOrCreateSchemaAsync(description.RowType, cancellationToken: cancellationToken));
        var items = description.SupportsSelection
            ? new OpenApiSchema
            {
                AnyOf =
                [
                    fullRow,
                    new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        AdditionalPropertiesAllowed = true,
                        Description = "The entity properties requested through field selection."
                    }
                ]
            }
            : fullRow;

        var jsonOptions = serializer.SerializerOptions;
        var dataName = options.Value.FieldNames.GetDataPropertyName(jsonOptions);
        var itemsName = jsonOptions.PropertyNamingPolicy?.ConvertName(nameof(Page<object>.Items)) ?? nameof(Page<object>.Items);
        foreach (var content in success.Content.Values)
        {
            if (content.Schema is not { } schema) continue;
            var array = new OpenApiSchema { Type = JsonSchemaType.Array, Items = items };
            content.Schema = description.IsStream ? array : new OpenApiSchema
            {
                AllOf = [schema],
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    [dataName] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object | JsonSchemaType.Null,
                        Properties = new Dictionary<string, IOpenApiSchema> { [itemsName] = array }
                    }
                }
            };
        }
    }
}
