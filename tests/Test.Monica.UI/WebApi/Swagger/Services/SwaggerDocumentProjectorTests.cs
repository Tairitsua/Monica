using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Monica.WebApi.UI.UISwagger.Services;
using Xunit;

namespace Test.Monica.UI.WebApi.Swagger.Services;

public sealed class SwaggerDocumentProjectorTests
{
    [Fact]
    public async Task ProjectAsync_WhenSchemaContainsCyclesCompositionsAndEnumMetadata_ShouldProjectStableReferencesAndUsages()
    {
        var document = new OpenApiDocument { Info = new OpenApiInfo { Title = "Test", Version = "v1" }, Paths = new OpenApiPaths(), Components = new OpenApiComponents { Schemas = new Dictionary<string, IOpenApiSchema>() } };
        var node = new OpenApiSchema { Type = JsonSchemaType.Object, Properties = new Dictionary<string, IOpenApiSchema>() };
        document.Components.Schemas["Node"] = node;
        node.Properties["parent"] = new OpenApiSchemaReference("Node", document);
        node.Properties["kind"] = new OpenApiSchema
        {
            Type = JsonSchemaType.Integer | JsonSchemaType.Null, Enum = [JsonValue.Create(7)],
            Extensions = new Dictionary<string, IOpenApiExtension>
            {
                ["x-enumNames"] = new JsonNodeExtension(new JsonArray("Ready")),
                ["x-enumDescriptions"] = new JsonNodeExtension(new JsonArray("Available"))
            }
        };
        node.Properties["complex"] = new OpenApiSchema
        {
            AllOf = [new OpenApiSchema { Type = JsonSchemaType.Object }],
            OneOf = [new OpenApiSchema { Type = JsonSchemaType.String }, new OpenApiSchema { Type = JsonSchemaType.Null }],
            AnyOf = [new OpenApiSchema { Type = JsonSchemaType.Boolean }]
        };
        document.Paths["/hub/Invoke"] = new OpenApiPathItem
        {
            Operations = new()
            {
                [HttpMethod.Post] = new OpenApiOperation
                {
                    Summary = "Call", Extensions = new Dictionary<string, IOpenApiExtension>
                    {
                        ["x-monica-documentation-only"] = new JsonNodeExtension(JsonValue.Create(true))
                    },
                    RequestBody = new OpenApiRequestBody { Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Node", document) }
                    }},
                    Responses = new OpenApiResponses { ["200"] = new OpenApiResponse { Description = "OK" } }
                }
            }
        };

        var projector = new SwaggerDocumentProjector();
        var model = await projector.ProjectAsync("test", document, TestContext.Current.CancellationToken);
        var schema = model.Schemas["Node"];
        Assert.True(schema.Properties.Single(property => property.Name == "parent").Schema.IsCircularReference);
        var kind = schema.Properties.Single(property => property.Name == "kind").Schema;
        Assert.True(kind.Nullable);
        Assert.Equal("7 · Ready — Available", Assert.Single(kind.EnumValues).Label);
        var composition = schema.Properties.Single(property => property.Name == "complex").Schema;
        Assert.Single(composition.AllOf);
        Assert.Equal(2, composition.OneOf.Length);
        Assert.Single(composition.AnyOf);
        var operation = Assert.Single(model.Operations);
        Assert.Equal("HUB", operation.Method);
        Assert.Equal("/hub", operation.HubRoute);
        Assert.Equal("Invoke", operation.HubMethod);
        Assert.True(operation.IsDocumentationOnly);
        Assert.Equal(operation.OperationKey, Assert.Single(model.SchemaUsages["Node"]).OperationKey);
        Assert.Matches("^[a-f0-9]+$", operation.OperationKey);
        Assert.Equal(operation.OperationKey, (await projector.ProjectAsync("test", document, TestContext.Current.CancellationToken)).Operations[0].OperationKey);
    }

    [Fact]
    public async Task ProjectAsync_WhenReferencesShareATarget_ShouldReuseChildrenAndKeepLocalDescriptionsAndUsages()
    {
        var id = new OpenApiSchema { Type = JsonSchemaType.Integer };
        var schemas = new Dictionary<string, IOpenApiSchema> { ["Id"] = id };
        var document = new OpenApiDocument
        {
            Info = new OpenApiInfo { Title = "Test", Version = "v1" },
            Paths = new OpenApiPaths(),
            Components = new OpenApiComponents { Schemas = schemas }
        };
        schemas["Item"] = new OpenApiSchema
        {
            Description = "Shared item",
            Properties = new Dictionary<string, IOpenApiSchema> { ["id"] = new OpenApiSchemaReference("Id", document) }
        };
        var source = new OpenApiSchemaReference("Item", document);
        var target = new OpenApiSchemaReference("Item", document);
        source.Reference.Description = "Source item";
        target.Reference.Description = "Target item";
        document.Paths["/copy"] = new OpenApiPathItem
        {
            Operations = new()
            {
                [HttpMethod.Post] = new OpenApiOperation
                {
                    RequestBody = new OpenApiRequestBody
                    {
                        Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new() { Schema = source } }
                    },
                    Responses = new OpenApiResponses
                    {
                        ["200"] = new OpenApiResponse
                        {
                            Description = "OK",
                            Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = new() { Schema = target } }
                        }
                    }
                }
            }
        };

        var projector = new SwaggerDocumentProjector();
        var ct = TestContext.Current.CancellationToken;
        var model = await projector.ProjectAsync("test", document, ct);
        var operation = Assert.Single(model.Operations);
        var input = Assert.Single(operation.RequestBody!.Content).Schema;
        var output = Assert.Single(Assert.Single(operation.Responses).Content).Schema;
        Assert.Equal("Shared item", model.Schemas["Item"].Description);
        Assert.Equal("Source item", input.Description);
        Assert.Equal("Target item", output.Description);
        Assert.Same(Assert.Single(input.Properties).Schema, Assert.Single(output.Properties).Schema);
        Assert.Equal(operation.OperationKey, Assert.Single(model.SchemaUsages["Item"]).OperationKey);
        Assert.Equal(operation.OperationKey, Assert.Single(model.SchemaUsages["Id"]).OperationKey);

        id.Type = JsonSchemaType.String;
        var refreshed = await projector.ProjectAsync("test", document, ct);
        Assert.Equal("string", Assert.Single(refreshed.Schemas["Item"].Properties).Schema.Type);
        Assert.Equal("integer", Assert.Single(input.Properties).Schema.Type);
    }

    [Fact]
    public async Task ProjectAsync_WhenComponentsReferToEachOther_ShouldCutTheBackEdgeRelativeToEachRoot()
    {
        var schemas = new Dictionary<string, IOpenApiSchema>();
        var document = new OpenApiDocument
        {
            Info = new OpenApiInfo { Title = "Test", Version = "v1" },
            Paths = new OpenApiPaths(),
            Components = new OpenApiComponents { Schemas = schemas }
        };
        schemas["Parent"] = new OpenApiSchema { Items = new OpenApiSchemaReference("Child", document) };
        schemas["Child"] = new OpenApiSchema { AdditionalProperties = new OpenApiSchemaReference("Parent", document) };

        var model = await new SwaggerDocumentProjector().ProjectAsync("test", document, TestContext.Current.CancellationToken);

        var child = model.Schemas["Parent"].Items!;
        Assert.False(child.IsCircularReference);
        Assert.True(child.AdditionalProperties!.IsCircularReference);
        Assert.Equal("Parent", child.AdditionalProperties.ReferenceName);
        var parent = model.Schemas["Child"].AdditionalProperties!;
        Assert.False(parent.IsCircularReference);
        Assert.True(parent.Items!.IsCircularReference);
        Assert.Equal("Child", parent.Items.ReferenceName);
    }

    [Theory]
    [InlineData("Monica.Core.Results.Result", "Result")]
    [InlineData("System.Collections.Generic.IReadOnlyList", "IReadOnlyList")]
    [InlineData("Result_Of_IReadOnlyList_Of_FlightDto", "Result<IReadOnlyList<FlightDto>>")]
    [InlineData("Monica.Core.Results.Result_Of_System.Collections.Generic.IReadOnlyList_Of_Flight.Contracts.FlightDto", "Result<IReadOnlyList<FlightDto>>")]
    [InlineData("System.Collections.Generic.Dictionary_Of_System.String_And_System.Int32", "Dictionary<String, Int32>")]
    [InlineData("Result_Of_Dictionary_Of_String_And_FlightDto", "Result<Dictionary<String, FlightDto>>")]
    [InlineData("_x003C__x003E_f__AnonymousType0_Of_String_DateTimeOffset", "Anonymous<String, DateTimeOffset>")]
    [InlineData("_x003C__x003E_f__AnonymousType12_Of_System.String_And_System.DateTimeOffset", "Anonymous<String, DateTimeOffset>")]
    [InlineData("FlightDto", "FlightDto")]
    public void FormatSchemaDisplayName_WhenComponentIdUsesClrEncoding_ShouldRenderReadableType(string id, string expected)
    {
        Assert.Equal(expected, SwaggerDocumentProjector.FormatSchemaDisplayName(id));
    }

    [Fact]
    public async Task ProjectAsync_WhenComponentHasFormattedDisplayName_ShouldKeepRawReferenceIdentity()
    {
        const string id = "Monica.Core.Results.Result_Of_System.Collections.Generic.IReadOnlyList_Of_Flight.Contracts.FlightDto";
        var document = new OpenApiDocument
        {
            Info = new OpenApiInfo { Title = "Test", Version = "v1" },
            Paths = new OpenApiPaths(),
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema> { [id] = new OpenApiSchema { Type = JsonSchemaType.Object } }
            }
        };
        document.Paths["/flights"] = new OpenApiPathItem
        {
            Operations = new()
            {
                [HttpMethod.Get] = new OpenApiOperation
                {
                    Responses = new OpenApiResponses
                    {
                        ["200"] = new OpenApiResponse
                        {
                            Description = "OK",
                            Content = new Dictionary<string, OpenApiMediaType>
                            {
                                ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchemaReference(id, document) }
                            }
                        }
                    }
                }
            }
        };

        var model = await new SwaggerDocumentProjector().ProjectAsync("test", document, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.Single(model.Schemas).Key);
        var operation = Assert.Single(model.Operations);
        Assert.Equal(id, Assert.Single(Assert.Single(operation.Responses).Content).Schema.ReferenceName);
        Assert.Equal(operation.OperationKey, Assert.Single(model.SchemaUsages[id]).OperationKey);
    }

    [Theory]
    [InlineData("Authored summary.\n\nAdditional prose.\n\n0 = Unknown\n\n201 = Created (Created successfully)", "Authored summary.\n\nAdditional prose.")]
    [InlineData("0 = Unknown\n\n201 = Created (Created successfully)", null)]
    [InlineData("Authored summary.\r\n\r\n0 = Unknown\r\n\r\n201 = Created (Created successfully)", "Authored summary.")]
    [InlineData("Authored prose explains 0 = Unknown.\n\nThis is not a generated list.", "Authored prose explains 0 = Unknown.\n\nThis is not a generated list.")]
    [InlineData("0 = Unknown\n\nAn authored paragraph without the remaining enum entries.", "0 = Unknown\n\nAn authored paragraph without the remaining enum entries.")]
    public void ProjectSchema_WhenEnumDescriptionContainsGeneratedList_ShouldKeepOnlyAuthoredProse(string description, string? expected)
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Integer,
            Description = description,
            Enum = [JsonValue.Create(0), JsonValue.Create(201)],
            Extensions = new Dictionary<string, IOpenApiExtension>
            {
                ["x-enumNames"] = new JsonNodeExtension(new JsonArray("Unknown", "Created")),
                ["x-enumDescriptions"] = new JsonNodeExtension(new JsonArray("Unknown", "Created successfully"))
            }
        };

        var projected = new SwaggerDocumentProjector().ProjectSchema(schema, new OpenApiDocument());

        Assert.Equal(expected, projected.Description);
        Assert.Equal(["0 · Unknown", "201 · Created — Created successfully"], projected.EnumValues.Select(value => value.Label));
    }

    [Fact]
    public void ProjectSchema_WhenEnumDescriptionsExtensionIsOmitted_ShouldRecoverGeneratedDescriptions()
    {
        const string summary = "0 = Unknown (an authored example)\n\nStatus options.";
        const string details = "Created (and registered).\n\nAdditional details.";
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Description = $"{summary}\n\n0 = Unknown\n\n201 = Created ({details})",
            Enum = [JsonValue.Create("Unknown"), JsonValue.Create("Created")],
            Extensions = new Dictionary<string, IOpenApiExtension>
            {
                ["x-enumNames"] = new JsonNodeExtension(new JsonArray("Unknown", "Created"))
            }
        };

        var projected = new SwaggerDocumentProjector().ProjectSchema(schema, new OpenApiDocument());

        Assert.Equal(summary, projected.Description);
        Assert.Equal(details, projected.EnumValues[1].Description);
        Assert.Equal("Created — " + details, projected.EnumValues[1].Label);
    }

    [Fact]
    public void ProjectSchema_WhenEnumReferenceHasGeneratedDescription_ShouldKeepReferenceProse()
    {
        const string enumList = "0 = Unknown\n\n201 = Created";
        var document = new OpenApiDocument
        {
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Status"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Integer,
                        Description = enumList,
                        Enum = [JsonValue.Create(0), JsonValue.Create(201)],
                        Extensions = new Dictionary<string, IOpenApiExtension>
                        {
                            ["x-enumNames"] = new JsonNodeExtension(new JsonArray("Unknown", "Created"))
                        }
                    }
                }
            }
        };
        var reference = new OpenApiSchemaReference("Status", document);
        reference.Reference.Description = "Current status.\n\n" + enumList;

        var projected = new SwaggerDocumentProjector().ProjectSchema(reference, document);

        Assert.Equal("Current status.", projected.Description);
        Assert.Equal(2, projected.EnumValues.Length);
    }

    [Fact]
    public void ProjectSchema_WhenEnumNamesAreNotSupplied_ShouldPreserveDescription()
    {
        const string description = "0 = Unknown\n\n201 = Created";
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Integer,
            Description = description,
            Enum = [JsonValue.Create(0), JsonValue.Create(201)]
        };

        var projected = new SwaggerDocumentProjector().ProjectSchema(schema, new OpenApiDocument());

        Assert.Equal(description, projected.Description);
    }

    [Fact]
    public async Task ProjectAsync_WhenParameterDescriptionIsMissing_ShouldFallBackToSchemaDescription()
    {
        var document = new OpenApiDocument
        {
            Info = new OpenApiInfo { Title = "Test", Version = "v1" },
            Paths = new OpenApiPaths
            {
                ["/items"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Get] = new OpenApiOperation
                        {
                            Parameters =
                            [
                                new OpenApiParameter
                                {
                                    Name = "category",
                                    In = ParameterLocation.Query,
                                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Category filter from schema." }
                                }
                            ]
                        }
                    }
                }
            }
        };

        var model = await new SwaggerDocumentProjector().ProjectAsync("v1", document, TestContext.Current.CancellationToken);
        var param = Assert.Single(Assert.Single(model.Operations).Parameters);
        Assert.Equal("Category filter from schema.", param.Description);
    }
}
