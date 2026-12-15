using System.Collections.Immutable;
using System.Globalization;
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
        var projection = new SchemaProjection(document);
        var schemas = (document.Components?.Schemas ?? new Dictionary<string, IOpenApiSchema>())
            .ToImmutableDictionary(pair => pair.Key, pair => projection.Project(pair.Value, pair.Key));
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
                        var schema = projection.Project(parameter.Schema);
                        var description = string.IsNullOrWhiteSpace(parameter.Description) ? schema.Description : parameter.Description;
                        return new SwaggerParameterModel(parameter.Name ?? "", parameter.In?.ToString() ?? "",
                            description, parameter.Required, schema,
                            (parameter.Example ?? parameter.Examples?.Values.FirstOrDefault()?.Value)?.ToJsonString(),
                            parameter.Explode);
                    }).ToImmutableArray();
                var request = operation.RequestBody is { } body
                    ? new SwaggerRequestBody(body.Description, body.Required, projection.Media(body.Content))
                    : null;
                var responses = (operation.Responses ?? []).Select(pair => new SwaggerResponseModel(pair.Key,
                    pair.Value.Description, projection.Media(pair.Value.Content),
                    (pair.Value.Headers ?? new Dictionary<string, IOpenApiHeader>()).Select(header =>
                        new SwaggerParameterModel(header.Key, "Header", header.Value.Description, header.Value.Required,
                            projection.Project(header.Value.Schema), header.Value.Example?.ToJsonString())).ToImmutableArray()))
                    .OrderBy(response => response.StatusCode, StringComparer.Ordinal).ToImmutableArray();
                var security = (operation.Security ?? document.Security ?? []).Select(requirement => requirement.Keys
                    .Select(key => key.Reference.Id ?? key.Name ?? "").ToImmutableArray()).ToImmutableArray();
                var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{verb.Method} {path}")));
                operations.Add(new SwaggerOperationModel(key, method, path, operation.OperationId, operation.Summary,
                    operation.Description, (operation.Tags ?? new HashSet<OpenApiTagReference>()).Select(tag => tag.Name ?? tag.Reference.Id ?? "").ToImmutableArray(),
                    operation.Deprecated, documentationOnly, parameters, request, responses, security));
            }
        }

        var projectedOperations = operations.ToImmutable();
        var usage = BuildUsageIndex(schemas.Keys, projectedOperations);
        using var json = new StringWriter(CultureInfo.InvariantCulture);
        await document.SerializeAsync(new OpenApiJsonWriter(json), OpenApiSpecVersion.OpenApi3_0, cancellationToken);
        return new SwaggerDocumentModel(name, document.Info.Title ?? name, document.Info.Version ?? "",
            document.Info.Description,
            (document.Servers ?? []).Select(server => new SwaggerServer(
                (server.Variables ?? new Dictionary<string, OpenApiServerVariable>()).Aggregate(server.Url ?? "/",
                    (url, variable) => url.Replace("{" + variable.Key + "}", variable.Value.Default, StringComparison.Ordinal)),
                server.Description)).ToImmutableArray(),
            projectedOperations, schemas,
            (document.Tags ?? new HashSet<OpenApiTag>()).Where(tag => tag.Name is not null).ToImmutableDictionary(tag => tag.Name!, tag => tag.Description),
            (document.Components?.SecuritySchemes ?? new Dictionary<string, IOpenApiSecurityScheme>()).Select(pair =>
                new SwaggerSecurityScheme(pair.Key, pair.Value.Type?.ToString() ?? "", pair.Value.Scheme,
                    pair.Value.Name, pair.Value.In?.ToString(), pair.Value.Description)).ToImmutableArray(),
            usage, json.ToString());
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<SwaggerOperationUsage>> BuildUsageIndex(
        IEnumerable<string> schemas, ImmutableArray<SwaggerOperationModel> operations)
    {
        var usage = schemas.ToDictionary(name => name, _ => new List<SwaggerOperationUsage>());
        var visited = new HashSet<SwaggerSchemaModel>(ReferenceEqualityComparer.Instance);
        var references = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
        {
            visited.Clear();
            references.Clear();
            foreach (var parameter in operation.Parameters) Collect(parameter.Schema);
            if (operation.RequestBody is { } body)
                foreach (var media in body.Content) Collect(media.Schema);
            foreach (var response in operation.Responses)
            {
                foreach (var media in response.Content) Collect(media.Schema);
                foreach (var header in response.Headers) Collect(header.Schema);
            }

            if (references.Count == 0) continue;
            var entry = new SwaggerOperationUsage(operation.OperationKey, operation.Method, operation.Path, operation.Title);
            foreach (var name in references)
                if (usage.TryGetValue(name, out var list)) list.Add(entry);
        }
        return usage.ToImmutableDictionary(pair => pair.Key, pair => (IReadOnlyList<SwaggerOperationUsage>)pair.Value.ToImmutableArray());

        void Collect(SwaggerSchemaModel schema)
        {
            if (!visited.Add(schema)) return;
            if (schema.ReferenceName is { } name) references.Add(name);
            foreach (var alias in schema.ReferenceAliases) references.Add(alias);
            foreach (var child in schema.Children) Collect(child);
        }
    }

    /// <summary>Expands one schema, cutting only edges that revisit an ancestor on the current path.</summary>
    public SwaggerSchemaModel ProjectSchema(IOpenApiSchema? schema, OpenApiDocument document, string? rootName = null) =>
        new SchemaProjection(document).Project(schema, rootName);

    private sealed class SchemaProjection(OpenApiDocument document)
    {
        private readonly Dictionary<IOpenApiSchema, SwaggerSchemaModel> _completed = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IOpenApiSchema> _active = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _ancestors = new(StringComparer.Ordinal);
        private int _cycles;

        public ImmutableArray<SwaggerMediaType> Media(IDictionary<string, OpenApiMediaType>? content) =>
            content?.Select(pair => new SwaggerMediaType(pair.Key, Project(pair.Value.Schema),
                (pair.Value.Example ?? pair.Value.Examples?.Values.FirstOrDefault()?.Value)?.ToJsonString())).ToImmutableArray() ?? [];

        public SwaggerSchemaModel Project(IOpenApiSchema? schema, string? rootName = null)
        {
            if (schema is null) return new SwaggerSchemaModel();
            if (rootName is null) return Visit(schema);
            _ancestors.Add(rootName);
            var result = Visit(schema);
            _ancestors.Remove(rootName);
            return result;
        }

        private SwaggerSchemaModel Visit(IOpenApiSchema current)
        {
            if (_completed.TryGetValue(current, out var completed)) return completed;
            if (!_active.Add(current))
            {
                _cycles++;
                return new SwaggerSchemaModel { ReferenceName = (current as OpenApiSchemaReference)?.Reference.Id, IsCircularReference = true };
            }

            // A branch containing a cut cycle depends on the path that reached it.
            var cycles = _cycles;
            var result = current is OpenApiSchemaReference reference ? Resolve(reference) : Expand(current);
            _active.Remove(current);
            if (cycles == _cycles) _completed.Add(current, result);
            return result;
        }

        private SwaggerSchemaModel Resolve(OpenApiSchemaReference reference)
        {
            var id = reference.Reference.Id;
            if (id is not null && !_ancestors.Add(id))
            {
                _cycles++;
                return new SwaggerSchemaModel { ReferenceName = id, IsCircularReference = true };
            }
            var target = id is not null && document.Components?.Schemas?.TryGetValue(id, out var schemaTarget) == true
                ? schemaTarget : reference.Target;
            var resolved = target is null ? null : Visit(target);
            if (id is not null) _ancestors.Remove(id);
            if (resolved is null) return new SwaggerSchemaModel { ReferenceName = id };

            var enumValues = resolved.EnumValues;
            var description = TrimGeneratedEnumDescription(reference.Reference.Description, ref enumValues);
            return resolved with
            {
                ReferenceName = id ?? resolved.ReferenceName,
                ReferenceAliases = resolved.ReferenceName is { } previous ? resolved.ReferenceAliases.Add(previous) : resolved.ReferenceAliases,
                Description = description ?? resolved.Description,
                EnumValues = enumValues
            };
        }

        private SwaggerSchemaModel Expand(IOpenApiSchema current)
        {
            var allOf = current.AllOf?.Select(Visit).ToImmutableArray() ?? [];
            var oneOf = current.OneOf?.Select(Visit).ToImmutableArray() ?? [];
            var anyOf = current.AnyOf?.Select(Visit).ToImmutableArray() ?? [];
            var type = current.Type ?? (current.Properties?.Count > 0 || current.AdditionalProperties is not null
                ? JsonSchemaType.Object : current.Items is not null ? JsonSchemaType.Array : 0);
            var typeName = type == 0
                ? InferCompositionType(oneOf.Concat(anyOf).Concat(allOf))
                : (type & ~JsonSchemaType.Null) == 0 ? "null" : (type & ~JsonSchemaType.Null).ToString().ToLowerInvariant();
            var names = ReadExtension(current.Extensions, "x-enumNames") as JsonArray;
            var descriptions = ReadExtension(current.Extensions, "x-enumDescriptions") as JsonArray;
            var enumValues = current.Enum?.Select((value, index) => new SwaggerEnumValue(value?.ToJsonString() ?? "null",
                ReadString(names, index), ReadString(descriptions, index))).ToImmutableArray() ?? [];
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
                Properties = current.Properties?.Select(pair =>
                    new SwaggerSchemaProperty(pair.Key, current.Required?.Contains(pair.Key) == true, Visit(pair.Value))).ToImmutableArray() ?? [],
                Items = current.Items is null ? null : Visit(current.Items),
                AdditionalProperties = current.AdditionalProperties is null ? null : Visit(current.AdditionalProperties),
                AdditionalPropertiesAllowed = current.AdditionalPropertiesAllowed,
                AllOf = allOf, OneOf = oneOf, AnyOf = anyOf
            };
        }
    }

    private static string InferCompositionType(IEnumerable<SwaggerSchemaModel> members)
    {
        var types = members.Select(member => member.Type).Where(type => type is not ("null" or "any")).Distinct().Take(2).ToArray();
        return types.Length == 1 ? types[0] : "any";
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

