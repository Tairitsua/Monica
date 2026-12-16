using System.Reflection;

namespace Monica.Tool.Extensions;

public static partial class ObjectExtensions
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static;

    /// <summary>Reads a named field from a runtime result object, or null when the field is absent.</summary>
    public static object? GetFieldValue(this object obj, string fieldName) =>
        obj.GetType().GetField(fieldName, Members | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(obj);

    /// <summary>Reads the most specific public property, falling back to a non-public property when necessary.</summary>
    public static object? GetPropertyValue(this object obj, string propertyName)
    {
        var type = obj.GetType();
        var property = Find(type, BindingFlags.Public) ?? Find(type, BindingFlags.NonPublic);
        return property?.GetValue(obj);

        PropertyInfo? Find(Type? declaringType, BindingFlags visibility)
        {
            for (; declaringType is not null; declaringType = declaringType.BaseType)
            {
                var candidate = declaringType.GetProperty(propertyName, Members | BindingFlags.DeclaredOnly | visibility);
                if (candidate is not null) return candidate;
            }

            return null;
        }
    }
}
