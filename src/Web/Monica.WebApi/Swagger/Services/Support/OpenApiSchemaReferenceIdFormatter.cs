using System.Collections.Concurrent;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.OpenApi;

namespace Monica.WebApi.Swagger.Services.Support;

internal static partial class OpenApiSchemaReferenceIdFormatter
{
    // Named options and their formatter are shared across requests for one document only.
    internal static Func<JsonTypeInfo, string?> Create()
    {
        var types = new ConcurrentDictionary<string, Type>(StringComparer.Ordinal);
        return info =>
        {
            if (OpenApiOptions.CreateDefaultSchemaReferenceId(info) is null) return null;
            var type = info.Type;
            var id = Format(type);
            var previous = types.GetOrAdd(id, type);
            if (previous != type)
                throw new InvalidOperationException(
                    $"OpenAPI schema component ID '{id}' is shared by CLR types '{previous.AssemblyQualifiedName}' and '{type.AssemblyQualifiedName}'.");
            return id;
        };
    }

    private static string Format(Type type)
    {
        if (type.IsArray)
            return $"{Format(type.GetElementType()!)}_Array{type.GetArrayRank()}";

        var name = (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName ?? type.Name;
        name = InvalidCharacters().Replace(Arity().Replace(name.Replace('+', '.'), ""),
            match => $"_x{(int)match.Value[0]:X4}_");
        return type.IsGenericType
            ? $"{name}_Of_{string.Join("_And_", type.GetGenericArguments().Select(Format))}"
            : name;
    }

    [GeneratedRegex("`[0-9]+")]
    private static partial Regex Arity();

    [GeneratedRegex("[^A-Za-z0-9._-]")]
    private static partial Regex InvalidCharacters();
}
