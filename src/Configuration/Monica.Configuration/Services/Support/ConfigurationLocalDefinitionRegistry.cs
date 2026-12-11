using System.Reflection;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Models;

namespace Monica.Configuration.Services.Support;

/// <summary>Owns executable descriptors obtained exclusively from successful local discovery.</summary>
internal sealed class ConfigurationLocalDefinitionRegistry
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ConfigurationLocalDefinitionDescriptor> _descriptors = new(StringComparer.OrdinalIgnoreCase);

    internal bool TryGet(string definitionKey, out ConfigurationLocalDefinitionDescriptor descriptor)
    {
        lock (_lock)
        {
            return _descriptors.TryGetValue(definitionKey, out descriptor!);
        }
    }

    internal ConfigurationLocalDefinitionDescriptor GetRequired(ConfigurationDefinition definition)
    {
        return TryGet(definition.DefinitionKey, out var descriptor)
            ? descriptor
            : throw new InvalidOperationException($"Definition '{definition.DefinitionKey}' has no local CLR type.");
    }

    internal ConfigurationLocalDefinitionDescriptor GetRequired(Type optionsType)
    {
        lock (_lock)
        {
            if (_descriptors.Values.FirstOrDefault(descriptor => descriptor.OptionsType == optionsType) is { } descriptor)
                return descriptor;
        }

        throw new InvalidOperationException($"Options type '{optionsType.FullName}' was not discovered locally.");
    }

    internal void RegisterRange(IEnumerable<ConfigurationDefinitionRegistration> registrations)
    {
        var descriptors = registrations.Select(registration => ConfigurationLocalDefinitionDescriptor.Create(
            registration.OptionsType, registration.Definition)).ToArray();
        lock (_lock)
        {
            foreach (var descriptor in descriptors)
            {
                _descriptors[descriptor.Definition.DefinitionKey] = descriptor;
            }
        }
    }
}

/// <summary>Couples a locally discovered schema to its finite, executable CLR property graph.</summary>
internal sealed record ConfigurationLocalDefinitionDescriptor(
    Type OptionsType,
    ConfigurationDefinition Definition,
    ConfigurationObjectNodeDescriptor Root)
{
    internal static ConfigurationLocalDefinitionDescriptor Create(Type type, ConfigurationDefinition definition)
    {
        EnsureRootConstructible(type, definition.DefinitionKey);
        return new(type, definition, Build(type, definition.Root));
    }

    internal static void EnsureRootConstructible(Type type, string definitionKey)
    {
        if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters
            || type.GetConstructor(Type.EmptyTypes) is null)
            throw new InvalidOperationException($"Configuration definition '{definitionKey}' requires a public parameterless constructor.");
    }

    private static ConfigurationObjectNodeDescriptor Build(Type type, ConfigurationNodeDefinition schema)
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
