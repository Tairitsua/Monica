using System.Collections.Concurrent;
using System.Reflection;
using Monica.ApplicationModel.ModelQuery.Annotations;

namespace Monica.WebApi.ModelQuery.Services;

internal static class QueryEnumAliases
{
    private static readonly ConcurrentDictionary<Type, Dictionary<string, Enum>> Aliases = new();

    public static string? First(Enum value) => value.GetType().GetField(value.ToString())
        ?.GetCustomAttribute<EnumAliasAttribute>()?.Names.FirstOrDefault();

    public static bool TryParse<T>(string? text, out T result) where T : struct, Enum
    {
        if (Aliases.GetOrAdd(typeof(T), BuildMap).TryGetValue(text ?? string.Empty, out var value))
        {
            result = (T)value;
            return true;
        }

        result = default;
        return false;
    }

    public static List<Enum> Find(Type type, string text)
    {
        if (!type.IsEnum || string.IsNullOrWhiteSpace(text)) return [];
        return Aliases.GetOrAdd(type, BuildMap)
            .Where(pair => pair.Key.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value)
            .ToList();
    }

    private static Dictionary<string, Enum> BuildMap(Type type)
    {
        var map = new Dictionary<string, Enum>(StringComparer.Ordinal);
        foreach (var name in Enum.GetNames(type))
        {
            var value = (Enum)Enum.Parse(type, name);
            map.Add(name, value);
            var aliases = type.GetField(name)?.GetCustomAttribute<EnumAliasAttribute>();
            if (aliases is null) continue;
            foreach (var alias in aliases.Names)
            {
                if (!string.IsNullOrEmpty(alias)) map[alias] = value;
            }
        }

        return map;
    }
}
