using System.Collections.Immutable;

namespace Monica.WebApi.UI.UISwagger.Models;

/// <summary>A projected document independent of mutable OpenAPI SDK objects.</summary>
public sealed record SwaggerDocumentModel(
    string Name, string Title, string Version, string? Description,
    ImmutableArray<SwaggerServer> Servers, ImmutableArray<SwaggerOperationModel> Operations,
    ImmutableDictionary<string, SwaggerSchemaModel> Schemas,
    ImmutableDictionary<string, string?> Tags,
    ImmutableArray<SwaggerSecurityScheme> SecuritySchemes,
    IReadOnlyDictionary<string, IReadOnlyList<SwaggerOperationUsage>> SchemaUsages,
    string RawJson);

/// <summary>A documented request base URL.</summary>
public sealed record SwaggerServer(string Url, string? Description);

/// <summary>A documented HTTP or SignalR operation contract.</summary>
public sealed record SwaggerOperationModel(
    string OperationKey, string Method, string Path, string? OperationId, string? Summary, string? Description,
    ImmutableArray<string> Tags, bool Deprecated, bool IsDocumentationOnly,
    ImmutableArray<SwaggerParameterModel> Parameters, SwaggerRequestBody? RequestBody,
    ImmutableArray<SwaggerResponseModel> Responses, ImmutableArray<ImmutableArray<string>> SecurityRequirements)
{
    /// <summary>Whether every security alternative contains at least one scheme.</summary>
    public bool IsSecured => SecurityRequirements.Length > 0 && SecurityRequirements.All(group => group.Length > 0);
    /// <summary>Display label when a summary is not provided.</summary>
    public string Title => Summary ?? OperationId ?? Path;
    /// <summary>SignalR hub prefix without the synthetic method segment.</summary>
    public string HubRoute => Path[..Math.Max(0, Path.LastIndexOf('/'))];
    /// <summary>SignalR invocation method.</summary>
    public string HubMethod => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>One projected parameter, including its cardinality and example.</summary>
public sealed record SwaggerParameterModel(string Name, string Location, string? Description, bool Required,
    SwaggerSchemaModel Schema, string? ExampleJson = null, bool Explode = true);

/// <summary>Request body media choices.</summary>
public sealed record SwaggerRequestBody(string? Description, bool Required, ImmutableArray<SwaggerMediaType> Content);

/// <summary>A documented media type and optional explicit example serialized as JSON.</summary>
public sealed record SwaggerMediaType(string ContentType, SwaggerSchemaModel Schema, string? ExampleJson);

/// <summary>Documented response contract, not a captured execution.</summary>
public sealed record SwaggerResponseModel(string StatusCode, string? Description,
    ImmutableArray<SwaggerMediaType> Content, ImmutableArray<SwaggerParameterModel> Headers);

/// <summary>A security scheme as declared by the document.</summary>
public sealed record SwaggerSecurityScheme(string Id, string Kind, string? Scheme, string? Name, string? Location,
    string? Description);

/// <summary>A reverse link to an operation using a component schema.</summary>
public sealed record SwaggerOperationUsage(string OperationKey, string Method, string Path, string Title);

/// <summary>A field's name, requiredness and projected contract.</summary>
public sealed record SwaggerSchemaProperty(string Name, bool Required, SwaggerSchemaModel Schema);

/// <summary>Wire value (JSON), optional symbolic name, and optional description from enum extensions.</summary>
public sealed record SwaggerEnumValue(string Json, string? Name, string? Description)
{
    public string Value => Json.StartsWith('"') ? System.Text.Json.JsonSerializer.Deserialize<string>(Json) ?? "" : Json;
    public string Label => Value + (string.IsNullOrEmpty(Name) || Name == Value ? "" : " · " + Name) +
        (string.IsNullOrEmpty(Description) || Description == Name ? "" : " — " + Description);
}

/// <summary>Immutable schema with shared branches. Circular edges stop at the reference.</summary>
public sealed record SwaggerSchemaModel
{
    public string Type { get; init; } = "any";
    public string? Format { get; init; }
    public string? Description { get; init; }
    public string? ReferenceName { get; init; }
    public ImmutableArray<string> ReferenceAliases { get; init; } = [];
    public bool IsCircularReference { get; init; }
    public bool Nullable { get; init; }
    public int? MinLength { get; init; }
    public int? MaxLength { get; init; }
    public string? Minimum { get; init; }
    public string? Maximum { get; init; }
    public string? Pattern { get; init; }
    public int? MinItems { get; init; }
    public int? MaxItems { get; init; }
    public bool? UniqueItems { get; init; }
    public string? DefaultJson { get; init; }
    public string? ExampleJson { get; init; }
    public ImmutableArray<SwaggerEnumValue> EnumValues { get; init; } = [];
    public ImmutableArray<SwaggerSchemaProperty> Properties { get; init; } = [];
    public SwaggerSchemaModel? Items { get; init; }
    public SwaggerSchemaModel? AdditionalProperties { get; init; }
    public bool AdditionalPropertiesAllowed { get; init; }
    public ImmutableArray<SwaggerSchemaModel> AllOf { get; init; } = [];
    public ImmutableArray<SwaggerSchemaModel> OneOf { get; init; } = [];
    public ImmutableArray<SwaggerSchemaModel> AnyOf { get; init; } = [];

    /// <summary>Enumerates all direct children, including composition members.</summary>
    public IEnumerable<SwaggerSchemaModel> Children
    {
        get
        {
            foreach (var property in Properties) yield return property.Schema;
            if (Items is not null) yield return Items;
            if (AdditionalProperties is not null) yield return AdditionalProperties;
            foreach (var member in AllOf) yield return member;
            foreach (var member in OneOf) yield return member;
            foreach (var member in AnyOf) yield return member;
        }
    }

    /// <summary>Flattened direct form/object properties, including allOf inheritance.</summary>
    public IEnumerable<SwaggerSchemaProperty> EffectiveProperties => Properties.Concat(AllOf.SelectMany(schema => schema.EffectiveProperties))
        .DistinctBy(property => property.Name);
}

