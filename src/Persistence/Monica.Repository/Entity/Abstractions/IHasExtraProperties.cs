using System.Globalization;
using System.Text.Json;

namespace Monica.Repository.Entity.Abstractions;

/// <summary>Exposes an entity-owned JSON object. Initialize the dictionary when constructing the entity.</summary>
public interface IHasExtraProperties
{
    /// <summary>Additional named values stored in the ExtraProperties column.</summary>
    ExtraPropertyDictionary ExtraProperties { get; }
}

/// <summary>Case-sensitive JSON field names. A stored null is distinct from an absent field.</summary>
[Serializable]
public class ExtraPropertyDictionary : Dictionary<string, object?>;

/// <summary>Read and update individual fields without replacing the entity's dictionary.</summary>
public static class HasExtraPropertiesExtensions
{
    /// <summary>
    /// Reads a scalar or returns the supplied fallback for a missing or null field. Numeric conversions
    /// use invariant culture. Nested JSON is available directly from the dictionary as a JsonElement.
    /// </summary>
    public static TProperty? GetProperty<TProperty>(this IHasExtraProperties source, string name,
        TProperty? defaultValue = default)
    {
        if (!source.ExtraProperties.TryGetValue(name, out var value) || value is null) return defaultValue;
        if (value is TProperty property) return property;
        if (value is JsonElement json) return json.Deserialize<TProperty>();

        var type = Nullable.GetUnderlyingType(typeof(TProperty)) ?? typeof(TProperty);
        if (type == typeof(Guid)) return (TProperty)(object)Guid.Parse((string)value);
        if (type.IsEnum)
        {
            return (TProperty)(value is string label
                ? Enum.Parse(type, label, ignoreCase: true)
                : Enum.ToObject(type, value));
        }

        return (TProperty)Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }

    /// <summary>Stores a JSON-serializable value, including null, and returns the same entity.</summary>
    public static TSource SetProperty<TSource>(this TSource source, string name, object? value)
        where TSource : IHasExtraProperties
    {
        source.ExtraProperties[name] = value;
        return source;
    }
}
