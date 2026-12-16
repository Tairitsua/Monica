using System.Diagnostics.CodeAnalysis;

namespace Monica.Tool.Extensions;

/// <summary>CLR type classification used by data conversion and module discovery.</summary>
public static class TypeExtensions
{
    /// <summary>Excludes strings from reference-class traversal.</summary>
    public static bool IsClassObject(this Type type) => type.IsClass && type != typeof(string);

    /// <summary>Recognizes built-in integral, floating-point and decimal types, including nullable forms.</summary>
    public static bool IsNumeric(this Type type)
    {
        var valueType = Nullable.GetUnderlyingType(type) ?? type;
        return !valueType.IsEnum && Type.GetTypeCode(valueType) is
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32
            or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
    }

    /// <summary>Recognizes DateTime and its nullable form.</summary>
    public static bool IsDateTime(this Type type) => type == typeof(DateTime) || type == typeof(DateTime?);

    /// <summary>Recognizes TimeSpan and its nullable form.</summary>
    public static bool IsTimeSpan(this Type type) => type == typeof(TimeSpan) || type == typeof(TimeSpan?);

    /// <summary>Recognizes Boolean and its nullable form.</summary>
    public static bool IsBoolean(this Type type) => type == typeof(bool) || type == typeof(bool?);

    /// <summary>Checks whether the supplied type can be used as the requested interface.</summary>
    public static bool IsImplementInterface<T>(this Type type) where T : class => typeof(T).IsAssignableFrom(type);

    /// <summary>Matches a generic interface definition against the type and its implemented interfaces.</summary>
    public static bool IsImplementInterfaceGeneric(this Type type, Type interfaceGenericType) =>
        type.IsImplementInterfaceGeneric(interfaceGenericType, out _);

    /// <summary>Returns the matching constructed interface, including the type itself when applicable.</summary>
    public static bool IsImplementInterfaceGeneric(this Type type, Type interfaceGenericType,
        [NotNullWhen(true)] out Type? exactGenericTypeDefinition)
    {
        exactGenericTypeDefinition = type.IsInterface && type.IsDerivedFromGenericType(interfaceGenericType)
            ? type
            : Array.Find(type.GetInterfaces(), candidate => candidate.IsDerivedFromGenericType(interfaceGenericType));
        return exactGenericTypeDefinition is not null;
    }

    /// <summary>Recognizes a constructed Nullable value type.</summary>
    public static bool IsNullableValueType(this Type type) => Nullable.GetUnderlyingType(type) is not null;

    /// <summary>Checks the type's own generic definition without walking base types.</summary>
    public static bool IsDerivedFromGenericType(this Type type, Type genericType) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == genericType;
}
