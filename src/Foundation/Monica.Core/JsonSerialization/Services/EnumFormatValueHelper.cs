using System.Collections.Concurrent;
using System.Reflection;
using Monica.Core.JsonSerialization.Annotations;

namespace Monica.Core.JsonSerialization.Services;

/// <summary>Shares the declared enum formats between JSON and persistence converters.</summary>
public static class EnumFormatValueHelper
{
    private static readonly ConcurrentDictionary<Type, Formats> CACHE = new();

    private static Formats For(Type type) => CACHE.GetOrAdd(type, static t => new Formats(t));

    internal static bool HasFormats(Type type) => For(type).ByText.Count != 0;

    /// <summary>Returns the declared format or the enum's normal string representation.</summary>
    public static string GetFormattedValue(Enum enumValue) =>
        For(enumValue.GetType()).ByValue.TryGetValue(enumValue, out var text) ? text : enumValue.ToString();

    /// <summary>Parses an enum name, numeric representation or exact formatted value.</summary>
    /// <exception cref="ArgumentException">The text does not identify a value.</exception>
    public static TEnum ParseFormattedValue<TEnum>(string formattedValue) where TEnum : struct, Enum =>
        TryParseFormattedValue<TEnum>(formattedValue, out var result)
            ? result
            : throw new ArgumentException($"The formatted value '{formattedValue}' could not be parsed to enum type {typeof(TEnum).Name}");

    /// <summary>Matches ordinary enum names without regard to case, then declared format values exactly.</summary>
    public static bool TryParseFormattedValue<TEnum>(string? formattedValue, out TEnum result) where TEnum : struct, Enum
    {
        if (Enum.TryParse(formattedValue, true, out result)) return true;
        if (formattedValue is null || !For(typeof(TEnum)).ByText.TryGetValue(formattedValue, out var value)) return false;

        result = (TEnum)value;
        return true;
    }

    // Only declared fields enter the index. Unknown input never grows it.
    private sealed class Formats
    {
        public readonly Dictionary<Enum, string> ByValue = [];
        public readonly Dictionary<string, Enum> ByText = new(StringComparer.Ordinal);

        public Formats(Type type)
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.GetCustomAttribute<EnumFormatValueAttribute>() is not { FormattedValue.Length: > 0 } format) continue;
                var value = (Enum)field.GetValue(null)!;
                // Aliases share a value. Keep the same member that Enum.ToString selects for writes.
                if (field.Name == value.ToString()) ByValue.Add(value, format.FormattedValue);
                ByText.TryAdd(format.FormattedValue, value);
            }
        }
    }
}
