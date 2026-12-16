namespace Monica.Tool.Extensions;


public static class GenericTypeExtensions
{

    /// <summary>
    /// Gets a namespace-qualified display name for arrays, generic types, nested classes, and anonymous types.
    /// </summary>
    /// <param name="type">The type whose display name is required.</param>
    /// <returns>The formatted type name, preserving array ranks and jagged array shapes.</returns>
    /// <exception cref="ArgumentNullException">The supplied type is null.</exception>
    public static string GetCleanFullName(this Type type)
    {
        if (type == null) throw new ArgumentNullException(nameof(type));
        return InnerGetCleanName(type);
        string InnerGetCleanName(Type curType, bool jumpDeclareType = false, bool getFullName = true)
        {
            if (curType.IsArray)
            {
                // Array.FullName embeds assembly identities when its element type is generic.
                var elementName = InnerGetCleanName(curType.GetElementType()!);
                var rank = curType.GetArrayRank();
                var suffix = rank == 1
                    ? curType.IsSZArray ? "[]" : "[*]"
                    : $"[{new string(',', rank - 1)}]";
                return elementName + suffix;
            }

            // Handle nested classes (highest priority) The + symbol in the type name indicates ​Nested Class​.
            if (curType.DeclaringType != null && !jumpDeclareType)
            {
                var parentName = curType.DeclaringType.GetCleanFullName();
                var currentName = InnerGetCleanName(curType, true, false);
                return $"{parentName}.{currentName}";
            }

            // Handling anonymous types
            if (curType.Name.Contains("AnonymousType", StringComparison.Ordinal))
            {
                var signature = string.Join("-", curType.GetProperties()
                    .Select(p => $"{p.Name}[{p.PropertyType.GetCleanFullName()}]"));
                return $"{curType.Assembly.GetName().Name}:AnonymousType_{signature}";
            }

            // Handling generic types
            if (curType.IsGenericType)
            {
                var genericTypeDef = curType.GetGenericTypeDefinition();
                var genericArgs = curType.GetGenericArguments().Select(t => InnerGetCleanName(t, true)).ToArray();

                // Construct full type name
                var typeName = getFullName ? genericTypeDef.FullName ?? genericTypeDef.Name : genericTypeDef.Name;
                var index = typeName.IndexOf('`');
                if (index != -1) typeName = typeName[..index];
                return typeName + $"<{string.Join(",", genericArgs)}>";
            }

            return getFullName ? curType.FullName ?? curType.Name : curType.Name;
        }
    }

    /// <summary>
    /// Get the compact name of the type (without namespace), handles generics, nested classes, and anonymous types
    /// </summary>
    public static string GetCleanName(this Type type)
    {
        if (type == null) throw new ArgumentNullException(nameof(type));
        return InnerGetCleanName(type);
        
        string InnerGetCleanName(Type curType, bool jumpDeclareType = false)
        {
            // Handle nested classes (highest priority)
            if (curType.DeclaringType != null && !jumpDeclareType)
            {
                var parentName = curType.DeclaringType.GetCleanName();
                var currentName = InnerGetCleanName(curType, true);
                return $"{parentName}.{currentName}";
            }

            // Handling anonymous types
            if (curType.Name.Contains("AnonymousType", StringComparison.Ordinal))
            {
                var signature = string.Join("-", curType.GetProperties()
                    .Select(p => $"{p.Name}[{p.PropertyType.GetCleanName()}]"));
                return $"AnonymousType_{signature}";
            }

            // Handling generic types
            if (curType.IsGenericType)
            {
                var genericTypeDef = curType.GetGenericTypeDefinition();
                var genericArgs = curType.GetGenericArguments().Select(t => InnerGetCleanName(t, true)).ToArray();

                // Get the type name without namespace
                var typeName = genericTypeDef.Name;
                var index = typeName.IndexOf('`');
                if (index != -1) typeName = typeName[..index];
                return typeName + $"<{string.Join(",", genericArgs)}>";
            }

            return curType.Name;
        }
    }

    public static string GetCleanName(this object @object)
    {
        return @object.GetType().GetCleanName();
    }

    public static string GetCleanFullName(this object @object)
    {
        return @object.GetType().GetCleanFullName();
    }
}
