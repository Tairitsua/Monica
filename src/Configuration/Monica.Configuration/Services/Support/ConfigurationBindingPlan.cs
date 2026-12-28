using System.Reflection;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

internal static class ConfigurationBindingPlan
{
    internal static void EnsureRootConstructible(Type type, string definitionKey)
    {
        if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters
            || type.GetConstructor(Type.EmptyTypes) is null)
            throw new InvalidOperationException($"Configuration definition '{definitionKey}' requires a public parameterless constructor.");
    }

    internal static ConfigurationObjectNodeDescriptor Build(Type type, ConfigurationNodeDefinition schema)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var properties = schema.NodeKind == ConfigurationNodeKind.Object
            ? type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0)
                .Select(property => (Property: property, Alias: property.GetCustomAttribute<ConfigurationKeyNameAttribute>()?.Name ?? property.Name))
                .Select(item => (item.Property, Schema: schema.Children.Single(child =>
                    string.Equals(child.Name, item.Alias, StringComparison.OrdinalIgnoreCase))))
                .Select(item => new ConfigurationObjectPropertyDescriptor(item.Property, Build(item.Property.PropertyType, item.Schema)))
                .ToArray()
            : [];
        var dictionary = FindGeneric(type, typeof(IDictionary<,>));
        var enumerable = FindGeneric(type, typeof(IEnumerable<>));
        var itemType = type.IsArray ? type.GetElementType() : enumerable?.GetGenericArguments()[0];
        return new ConfigurationObjectNodeDescriptor(
            type,
            schema,
            properties,
            schema.ListTemplate is { } list && itemType is not null ? Build(itemType, list.ItemTemplate) : null,
            schema.DictionaryTemplate is { } map && dictionary is not null
                ? Build(dictionary.GetGenericArguments()[1], map.ValueTemplate) : null,
            dictionary?.GetGenericArguments()[0]);
    }

    internal static Type? FindGeneric(Type type, Type generic)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == generic
            ? type
            : type.GetInterfaces().FirstOrDefault(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == generic);
    }

}

internal sealed record ConfigurationObjectNodeDescriptor(
    Type Type,
    ConfigurationNodeDefinition Schema,
    IReadOnlyList<ConfigurationObjectPropertyDescriptor> Properties,
    ConfigurationObjectNodeDescriptor? ListItem,
    ConfigurationObjectNodeDescriptor? DictionaryValue,
    Type? DictionaryKeyType);

internal sealed record ConfigurationObjectPropertyDescriptor(PropertyInfo Property, ConfigurationObjectNodeDescriptor Node);
