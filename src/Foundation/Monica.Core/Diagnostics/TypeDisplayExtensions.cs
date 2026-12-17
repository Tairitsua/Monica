namespace Monica.Core.Diagnostics;

/// <summary>Human-readable CLR type names for module diagnostics, preserving generic arguments and array shape.</summary>
public static class TypeDisplayExtensions
{
    /// <summary>Formats a type with its namespace and without assembly identities.</summary>
    public static string GetCleanFullName(this Type type) => Format(type, qualified: true);

    /// <summary>Formats a type without namespaces for compact labels.</summary>
    public static string GetCleanName(this Type type) => Format(type, qualified: false);

    private static string Format(Type type, bool qualified)
    {
        // A generic parameter points back to the declaring type that owns it.
        if (type.IsGenericParameter) return type.Name;
        if (type.IsArray)
        {
            var rank = type.GetArrayRank();
            var suffix = rank == 1 ? type.IsSZArray ? "[]" : "[*]" : $"[{new string(',', rank - 1)}]";
            return Format(type.GetElementType()!, qualified) + suffix;
        }

        if (type.Name.Contains("AnonymousType", StringComparison.Ordinal))
        {
            var signature = string.Join("-", type.GetProperties()
                .Select(p => $"{p.Name}[{Format(p.PropertyType, qualified)}]"));
            var prefix = qualified ? $"{type.Assembly.GetName().Name}:" : string.Empty;
            return $"{prefix}AnonymousType_{signature}";
        }

        return FormatNamedType(type, type.GetGenericArguments(), qualified);
    }

    private static string FormatNamedType(Type type, Type[] arguments, bool qualified)
    {
        var name = type.Name;
        var marker = name.IndexOf('`');
        if (marker >= 0) name = name[..marker];

        if (type.DeclaringType is { } parent)
        {
            // Nested types repeat their declaring type's parameters before their own.
            var inherited = parent.GetGenericArguments().Length;
            name = $"{FormatNamedType(parent, arguments[..inherited], qualified)}.{name}";
            arguments = arguments[inherited..];
        }
        else if (qualified && !string.IsNullOrEmpty(type.Namespace))
        {
            name = $"{type.Namespace}.{name}";
        }

        if (arguments.Length == 0) return name;
        return $"{name}<{string.Join(",", arguments.Select(argument => Format(argument, qualified)))}>";
    }
}
