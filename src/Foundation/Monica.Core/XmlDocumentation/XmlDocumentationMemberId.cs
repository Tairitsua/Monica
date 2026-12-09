using System.Reflection;

namespace Monica.Core.XmlDocumentation;

/// <summary>Formats reflection members using the C# compiler's XML documentation identifiers.</summary>
public static class XmlDocumentationMemberId
{
    /// <summary>Gets the declaration ID for a type, method, property, or field.</summary>
    public static string GetId(MemberInfo member)
    {
        if (member is Type type) return $"T:{DeclarationName(type)}";
        if (member.DeclaringType is { IsConstructedGenericType: true } declaringType)
            member = declaringType.GetGenericTypeDefinition().GetMemberWithSameMetadataDefinitionAs(member);

        var name = $"{DeclarationName(member.DeclaringType!)}.{member.Name.Replace('.', '#')}";
        return member switch
        {
            MethodInfo method => MethodId(name, method),
            PropertyInfo property => $"P:{name}{Parameters(property.GetIndexParameters())}",
            FieldInfo => $"F:{name}",
            _ => throw new ArgumentException("Unsupported XML documentation member.", nameof(member))
        };
    }

    private static string MethodId(string name, MethodInfo method)
    {
        if (method.IsGenericMethod)
        {
            method = method.GetGenericMethodDefinition();
            name += $"``{method.GetGenericArguments().Length}";
        }
        var conversion = method.Name is "op_Implicit" or "op_Explicit" ? $"~{ParameterName(method.ReturnType)}" : "";
        return $"M:{name}{Parameters(method.GetParameters())}{conversion}";
    }

    private static string Parameters(ParameterInfo[] parameters) =>
        parameters.Length == 0 ? "" : $"({string.Join(",", parameters.Select(p => ParameterName(p.ParameterType)))})";

    private static string DeclarationName(Type type) =>
        (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName!.Replace('+', '.');

    private static string ParameterName(Type type)
    {
        if (type.IsByRef) return ParameterName(type.GetElementType()!) + "@";
        if (type.IsPointer) return ParameterName(type.GetElementType()!) + "*";
        if (type.IsArray)
        {
            var suffix = type.IsSZArray ? "[]" : $"[{string.Join(",", Enumerable.Repeat("0:", type.GetArrayRank()))}]";
            return ParameterName(type.GetElementType()!) + suffix;
        }
        if (type.IsGenericParameter)
            return (type.IsGenericMethodParameter ? "``" : "`") + type.GenericParameterPosition;
        if (!type.IsGenericType) return DeclarationName(type);

        var arguments = type.GetGenericArguments();
        var offset = 0;
        var parts = DeclarationName(type).Split('.');
        for (var index = 0; index < parts.Length; index++)
        {
            var tick = parts[index].IndexOf('`');
            if (tick < 0) continue;
            var arity = int.Parse(parts[index].AsSpan(tick + 1));
            parts[index] = parts[index][..tick] + "{" +
                string.Join(",", arguments.Skip(offset).Take(arity).Select(ParameterName)) + "}";
            offset += arity;
        }
        return string.Join(".", parts);
    }
}
