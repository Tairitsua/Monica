using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Monica.WebApi.UI.UISwagger.Models;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Projects a startup OpenAPI document into stable presentation and request contracts.</summary>
public sealed class SwaggerDocumentProjector
{
    /// <summary>Formats a component ID for display without changing its reference or URL identity.</summary>
    public static string FormatSchemaDisplayName(string schemaId)
    {
        const string of = "_Of_";
        const string and = "_And_";
        var genericIndex = schemaId.IndexOf(of, StringComparison.Ordinal);
        var name = genericIndex < 0 ? schemaId : schemaId[..genericIndex];
        name = name[(name.LastIndexOf('.') + 1)..];
        var anonymous = name.StartsWith("_x003C__x003E_f__AnonymousType", StringComparison.Ordinal);
        if (anonymous) name = "Anonymous";
        if (genericIndex < 0) return name;

        var arguments = schemaId[(genericIndex + of.Length)..];
        if (anonymous && !arguments.Contains(of, StringComparison.Ordinal) && !arguments.Contains(and, StringComparison.Ordinal))
            return $"{name}<{string.Join(", ", arguments.Split('_').Select(FormatSchemaDisplayName))}>";

        return $"{name}<{FormatArguments(arguments)}>";

        static string FormatArguments(string encoded)
        {
            var separator = encoded.IndexOf(and, StringComparison.Ordinal);
            var nested = encoded.IndexOf(of, StringComparison.Ordinal);
            // The encoding omits arity. A generic chain owns the remaining arguments at its depth.
            return separator >= 0 && (nested < 0 || separator < nested)
                ? $"{FormatSchemaDisplayName(encoded[..separator])}, {FormatArguments(encoded[(separator + and.Length)..])}"
                : FormatSchemaDisplayName(encoded);
        }
    }

    /// <summary>Projects OpenAPI 3.0 with path-scoped reference expansion and deterministic operation keys.</summary>
    public async Task<SwaggerDocumentModel> ProjectAsync(string name, OpenApiDocument document, CancellationToken cancellationToken = default)
    {
        var schemas = (document.Components?.Schemas ?? new Dictionary<string, IOpenApiSchema>())
            .ToImmutableDictionary(pair => pair.Key, pair => ProjectSchema(pair.Value, document, pair.Key));
        var operations = ImmutableArray.CreateBuilder<SwaggerOperationModel>();
        foreach (var (path, item) in document.Paths.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (item.Operations is null) continue;
            foreach (var (verb, operation) in item.Operations.OrderBy(pair => pair.Key.Method, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var documentationOnly = ReadExtension(operation.Extensions, "x-monica-documentation-only") is JsonValue flag &&
                    flag.TryGetValue<bool>(out var isDocOnly) && isDocOnly;
                var method = documentationOnly ? "HUB" : verb.Method.ToUpperInvariant();
                var parameters = (operation.Parameters ?? []).Concat(item.Parameters ?? [])
                    .DistinctBy(parameter => (parameter.In, parameter.Name))
                    .Select(parameter =>
                    {
                        var schema = ProjectSchema(parameter.Schema, document);
                        var description = string.IsNullOrWhiteSpace(parameter.Description) ? schema.Description : parameter.Description;
                        return new SwaggerParameterModel(parameter.Name ?? "", parameter.In?.ToString() ?? "",
                            description, parameter.Required, schema,
                            (parameter.Example ?? parameter.Examples?.Values.FirstOrDefault()?.Value)?.ToJsonString(),
                            parameter.Explode);
                    }).ToImmutableArray();
                var request = operation.RequestBody is { } body
                    ? new SwaggerRequestBody(body.Description, body.Required, Media(body.Content, document))
                    : null;
                var responses = (operation.Responses ?? []).Select(pair => new SwaggerResponseModel(pair.Key,
                    pair.Value.Description, Media(pair.Value.Content, document),
                    (pair.Value.Headers ?? new Dictionary<string, IOpenApiHeader>()).Select(header =>
                        new SwaggerParameterModel(header.Key, "Header", header.Value.Description, header.Value.Required,
                            ProjectSchema(header.Value.Schema, document), header.Value.Example?.ToJsonString())).ToImmutableArray()))
                    .OrderBy(response => response.StatusCode, StringComparer.Ordinal).ToImmutableArray();
                var security = (operation.Security ?? document.Security ?? []).Select(requirement => requirement.Keys
                    .Select(key => key.Reference.Id ?? key.Name ?? "").ToImmutableArray()).ToImmutableArray();
                var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{verb.Method} {path}")));
                operations.Add(new SwaggerOperationModel(key, method, path, operation.OperationId, operation.Summary,
                    operation.Description, (operation.Tags ?? new HashSet<OpenApiTagReference>()).Select(tag => tag.Name ?? tag.Reference.Id ?? "").ToImmutableArray(),
                    operation.Deprecated, documentationOnly, parameters, request, responses, security));
            }
        }

        var usage = schemas.Keys.ToDictionary(schema => schema, _ => new List<SwaggerOperationUsage>());
        foreach (var operation in operations)
        {
            var roots = operation.Parameters.Select(parameter => parameter.Schema)
                .Concat(operation.RequestBody?.Content.Select(media => media.Schema) ?? [])
                .Concat(operation.Responses.SelectMany(response => response.Content.Select(media => media.Schema)
                    .Concat(response.Headers.Select(header => header.Schema))));
            foreach (var schema in roots.SelectMany(References).Distinct(StringComparer.Ordinal))
                if (usage.TryGetValue(schema, out var list))
                    list.Add(new SwaggerOperationUsage(operation.OperationKey, operation.Method, operation.Path, operation.Title));
        }

        var raw = await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_0, cancellationToken);
        return new SwaggerDocumentModel(name, document.Info.Title ?? name, document.Info.Version ?? "",
            document.Info.Description,
            (document.Servers ?? []).Select(server => new SwaggerServer(
                (server.Variables ?? new Dictionary<string, OpenApiServerVariable>()).Aggregate(server.Url ?? "/",
                    (url, variable) => url.Replace("{" + variable.Key + "}", variable.Value.Default, StringComparison.Ordinal)),
                server.Description)).ToImmutableArray(),
            operations.ToImmutable(), schemas,
            (document.Tags ?? new HashSet<OpenApiTag>()).Where(tag => tag.Name is not null).ToImmutableDictionary(tag => tag.Name!, tag => tag.Description),
            (document.Components?.SecuritySchemes ?? new Dictionary<string, IOpenApiSecurityScheme>()).Select(pair =>
                new SwaggerSecurityScheme(pair.Key, pair.Value.Type?.ToString() ?? "", pair.Value.Scheme,
                    pair.Value.Name, pair.Value.In?.ToString(), pair.Value.Description)).ToImmutableArray(),
            usage.ToImmutableDictionary(pair => pair.Key, pair => (IReadOnlyList<SwaggerOperationUsage>)pair.Value.ToImmutableArray()),
            raw);
    }

    /// <summary>Expands one schema while stopping ancestor cycles, not independent sibling references.</summary>
    public SwaggerSchemaModel ProjectSchema(IOpenApiSchema? schema, OpenApiDocument document, string? rootName = null)
    {
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        if (rootName is not null) ancestors.Add(rootName);
        var active = new HashSet<IOpenApiSchema>(ReferenceEqualityComparer.Instance);
        return Visit(schema);

        SwaggerSchemaModel Visit(IOpenApiSchema? current)
        {
            if (current is null) return new SwaggerSchemaModel();
            if (current is OpenApiSchemaReference reference)
            {
                var id = reference.Reference.Id;
                if (id is not null && !ancestors.Add(id))
                    return new SwaggerSchemaModel { ReferenceName = id, IsCircularReference = true };
                try
                {
                    var target = id is not null && document.Components?.Schemas?.TryGetValue(id, out var schemaTarget) == true
                        ? schemaTarget : reference.Target;
                    if (target is null)
                        return new SwaggerSchemaModel { ReferenceName = id };
                    var resolved = Visit(target);
                    var referenceEnumValues = resolved.EnumValues;
                    var referenceDescription = TrimGeneratedEnumDescription(reference.Reference.Description, ref referenceEnumValues);
                    return resolved with
                    {
                        ReferenceName = id ?? resolved.ReferenceName,
                        ReferenceAliases = resolved.ReferenceName is { } previous ? resolved.ReferenceAliases.Add(previous) : resolved.ReferenceAliases,
                        Description = referenceDescription ?? resolved.Description,
                        EnumValues = referenceEnumValues
                    };
                }
                finally
                {
                    if (id is not null) ancestors.Remove(id);
                }
            }

            if (!active.Add(current))
                return new SwaggerSchemaModel { IsCircularReference = true };

            try
            {
                var allOf = (current.AllOf ?? []).Select(Visit).ToImmutableArray();
                var oneOf = (current.OneOf ?? []).Select(Visit).ToImmutableArray();
                var anyOf = (current.AnyOf ?? []).Select(Visit).ToImmutableArray();
                var type = current.Type ?? (current.Properties?.Count > 0 || current.AdditionalProperties is not null
                    ? JsonSchemaType.Object : current.Items is not null ? JsonSchemaType.Array : 0);
                var typeName = type == 0
                    ? InferCompositionType(oneOf.Concat(anyOf).Concat(allOf))
                    : (type & ~JsonSchemaType.Null) == 0 ? "null" : (type & ~JsonSchemaType.Null).ToString().ToLowerInvariant();
                var names = ReadExtension(current.Extensions, "x-enumNames") as JsonArray;
                var descriptions = ReadExtension(current.Extensions, "x-enumDescriptions") as JsonArray;
                var enumValues = (current.Enum ?? []).Select((value, index) => new SwaggerEnumValue(value?.ToJsonString() ?? "null",
                    ReadString(names, index), ReadString(descriptions, index))).ToImmutableArray();
                var description = TrimGeneratedEnumDescription(current.Description, ref enumValues);
                return new SwaggerSchemaModel
                {
                    Type = typeName,
                    Format = current.Format, Description = description,
                    Nullable = (type & JsonSchemaType.Null) != 0 || oneOf.Any(option => option.Type == "null" || option.Nullable) ||
                        anyOf.Any(option => option.Type == "null" || option.Nullable),
                    MinLength = current.MinLength, MaxLength = current.MaxLength, Minimum = current.Minimum, Maximum = current.Maximum,
                    Pattern = current.Pattern, MinItems = current.MinItems, MaxItems = current.MaxItems, UniqueItems = current.UniqueItems,
                    DefaultJson = current.Default?.ToJsonString(),
                    ExampleJson = (current.Example ?? current.Examples?.FirstOrDefault())?.ToJsonString(),
                    EnumValues = enumValues,
                    Properties = (current.Properties ?? new Dictionary<string, IOpenApiSchema>()).Select(pair =>
                        new SwaggerSchemaProperty(pair.Key, current.Required?.Contains(pair.Key) == true, Visit(pair.Value))).ToImmutableArray(),
                    Items = current.Items is null ? null : Visit(current.Items),
                    AdditionalProperties = current.AdditionalProperties is null ? null : Visit(current.AdditionalProperties),
                    AdditionalPropertiesAllowed = current.AdditionalPropertiesAllowed,
                    AllOf = allOf, OneOf = oneOf, AnyOf = anyOf
                };
            }
            finally
            {
                active.Remove(current);
            }
        }
    }

    private static string InferCompositionType(IEnumerable<SwaggerSchemaModel> members)
    {
        var types = members.Select(member => member.Type).Where(type => type is not ("null" or "any")).Distinct().Take(2).ToArray();
        return types.Length == 1 ? types[0] : "any";
    }

    private ImmutableArray<SwaggerMediaType> Media(IDictionary<string, OpenApiMediaType>? content, OpenApiDocument document) =>
        (content ?? new Dictionary<string, OpenApiMediaType>()).Select(pair =>
            new SwaggerMediaType(pair.Key, ProjectSchema(pair.Value.Schema, document),
                (pair.Value.Example ?? pair.Value.Examples?.Values.FirstOrDefault()?.Value)?.ToJsonString())).ToImmutableArray();

    private static IEnumerable<string> References(SwaggerSchemaModel schema)
    {
        if (schema.ReferenceName is { } reference) yield return reference;
        foreach (var alias in schema.ReferenceAliases) yield return alias;
        foreach (var child in schema.Children)
            foreach (var nested in References(child))
                yield return nested;
    }

    private static JsonNode? ReadExtension(IDictionary<string, IOpenApiExtension>? extensions, string key) =>
        extensions?.TryGetValue(key, out var value) == true && value is JsonNodeExtension json ? json.Node : null;

    private static string? TrimGeneratedEnumDescription(string? description, ref ImmutableArray<SwaggerEnumValue> values)
    {
        if (string.IsNullOrWhiteSpace(description) || values.Length == 0 || values.Any(value => string.IsNullOrEmpty(value.Name)))
            return description;

        // Monica appends a numeric 'value = Name (description)' paragraph per symbol, even for string enums.
        // Match the complete generated suffix, keeping the author's prose and recovering details when the
        // optional x-enumDescriptions extension was not emitted.
        const string separator = @"\r?\n\r?\n";
        var paragraphs = values.Select((value, index) => @"[+-]?[0-9]+ = " + Regex.Escape(value.Name!) +
            (value.Description is null
                ? $@"(?: \((?<detail{index}>.*?)\))?"
                : value.Description == value.Name ? "" : Regex.Escape($" ({value.Description})")));
        var pattern = $@"(?:\A|{separator}){string.Join(separator, paragraphs)}\z";
        var match = Regex.Match(description.TrimEnd(), pattern, RegexOptions.Singleline | RegexOptions.RightToLeft);
        if (!match.Success)
            return description;
        for (var index = 0; index < values.Length; index++)
            if (match.Groups[$"detail{index}"] is { Success: true } detail)
                values = values.SetItem(index, values[index] with { Description = detail.Value });

        var authored = description[..match.Index].TrimEnd();
        return authored.Length == 0 ? null : authored;
    }

    private static string? ReadString(JsonArray? values, int index) =>
        values is not null && index < values.Count ? values[index]?.ToString() : null;
}

