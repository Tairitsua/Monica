using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Monica.Generators.ChangeDataGenerator;

/// <summary>
/// Entity analyzer, used to analyze entity classes and their properties
/// </summary>
internal class EntityAnalyzer(Compilation compilation, CancellationToken cancellationToken)
{
    private static readonly string[] IgnoredPropertyNames = ["Id", "ExtraProperties", "ConcurrencyStamp"];

    private readonly INamedTypeSymbol? _ownedAttributeSymbol = compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.OwnedAttribute");
    private readonly INamedTypeSymbol? _changeItemPropertyAttributeSymbol = compilation.GetTypeByMetadataName("Monica.ApplicationModel.ChangeTracking.Annotations.ChangeEntryPropertyAttribute");
    private readonly INamedTypeSymbol? _notMappedAttributeSymbol = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute");
    private readonly INamedTypeSymbol? _jsonIgnoreAttributeSymbol = compilation.GetTypeByMetadataName("System.Text.Json.Serialization.JsonIgnoreAttribute");
    private readonly INamedTypeSymbol? _dateTimeSymbol = compilation.GetTypeByMetadataName("System.DateTime");
    private readonly INamedTypeSymbol? _dateTimeOffsetSymbol = compilation.GetTypeByMetadataName("System.DateTimeOffset");
    private readonly INamedTypeSymbol? _timeSpanSymbol = compilation.GetTypeByMetadataName("System.TimeSpan");
    private readonly INamedTypeSymbol? _guidSymbol = compilation.GetTypeByMetadataName("System.Guid");
    private readonly INamedTypeSymbol? _listSymbol = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1");
    private readonly INamedTypeSymbol? _iListSymbol = compilation.GetTypeByMetadataName("System.Collections.Generic.IList`1");

    /// <summary>
    /// Analyze entity classes and extract all attribute information that needs to be generated
    /// </summary>
    public EntityAnalysisResult? AnalyzeEntity(INamedTypeSymbol entitySymbol)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var properties = new List<PropertyInfo>();
            var path = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            AnalyzePropertiesRecursive(entitySymbol, properties, path, "");
            return new EntityAnalysisResult(entitySymbol, properties.ToImmutableList());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Recursively parse properties, handle nested Owned types and optional navigation properties
    /// </summary>
    private void AnalyzePropertiesRecursive(
        INamedTypeSymbol typeSymbol,
        List<PropertyInfo> properties,
        HashSet<INamedTypeSymbol> path,
        string propertyPathPrefix,
        bool isFromOptionalNavigation = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!path.Add(typeSymbol)) return;

        var publicProperties = typeSymbol
            .GetMembers()
            .OfType<IPropertySymbol>()
            .Where(p => p.DeclaredAccessibility == Accessibility.Public)
            .Where(p => !p.IsStatic)
            .Where(p => p.SetMethod != null)
            .Where(p => !IsIgnoredProperty(p));

        foreach (var property in publicProperties)
        {
            var propertyPath = string.IsNullOrEmpty(propertyPathPrefix) 
                ? property.Name 
                : $"{propertyPathPrefix}.{property.Name}";

            if (property.Type is INamedTypeSymbol ownedType && IsOwnedType(ownedType))
            {
                AnalyzePropertiesRecursive(ownedType, properties, path, propertyPath, isFromOptionalNavigation);
            }
            else if (GetOptionalNavigationType(property.Type) is { } navigationType)
            {
                AnalyzePropertiesRecursive(navigationType, properties, path, propertyPath, true);
            }
            else if (CreatePropertyInfo(property, propertyPath, isFromOptionalNavigation) is { } info)
            {
                properties.Add(info);
            }
        }

        path.Remove(typeSymbol);
    }

    /// <summary>
    /// Create attribute information
    /// </summary>
    private PropertyInfo? CreatePropertyInfo(
        IPropertySymbol property,
        string propertyPath,
        bool isFromOptionalNavigation = false)
    {
        try
        {
            var xmlDoc = ExtractXmlDocumentation(property);
            var isNullable = IsNullableType(property.Type);
            var propertyType = GetPropertyType(property.Type);
            var displayName = GetPropertyDisplayName(property);

            return new PropertyInfo(
                property.Name,
                propertyPath,
                propertyType,
                property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isNullable,
                isFromOptionalNavigation,
                property,
                xmlDoc,
                displayName
            );
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extract XML document comments
    /// </summary>
    private string? ExtractXmlDocumentation(IPropertySymbol property)
    {
        // Using XML document comments
        var xmlDoc = property.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xmlDoc))
            return null;

        try
        {
            var summaryStart = xmlDoc!.IndexOf("<summary>");
            var summaryEnd = xmlDoc.IndexOf("</summary>");
            
            if (summaryStart >= 0 && summaryEnd > summaryStart)
            {
                var summary = xmlDoc.Substring(summaryStart + 9, summaryEnd - summaryStart - 9).Trim();
                return string.IsNullOrWhiteSpace(summary) ? null : summary;
            }
        }
        catch
        {
            // Ignore parsing errors
        }

        return null;
    }

    /// <summary>
    /// Check if it is of type Owned
    /// </summary>
    private bool IsOwnedType(INamedTypeSymbol type) => HasAttribute(type.GetAttributes(), _ownedAttributeSymbol);

    /// <summary>
    /// Gets the complex type flattened into an optional navigation group.
    /// </summary>
    private INamedTypeSymbol? GetOptionalNavigationType(ITypeSymbol type)
    {
        if (!IsNullableType(type) || GetUnderlyingType(type) is not INamedTypeSymbol target) return null;
        return IsBuiltInType(target) || IsOwnedType(target) ? null : target;
    }

    /// <summary>
    /// Check if it is a built-in type
    /// </summary>
    private bool IsBuiltInType(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum || type.SpecialType != SpecialType.None)
            return true;

        if (SymbolEquals(type, _dateTimeSymbol) ||
            SymbolEquals(type, _dateTimeOffsetSymbol) ||
            SymbolEquals(type, _timeSpanSymbol) ||
            SymbolEquals(type, _guidSymbol))
        {
            return true;
        }

        if (!type.IsGenericType)
            return false;

        return SymbolEquals(type.OriginalDefinition, _listSymbol) ||
               SymbolEquals(type.OriginalDefinition, _iListSymbol);
    }

    /// <summary>
    /// Check if it is a nullable type
    /// </summary>
    private bool IsNullableType(ITypeSymbol type)
    {
        return type.IsReferenceType || IsNullableValueType(type);
    }

    /// <summary>
    /// Get attribute type string
    /// </summary>
    private string GetPropertyType(ITypeSymbol type)
    {
        // If it is already a nullable type, return directly
        if (IsNullableType(type))
        {
            return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        // For value types, add the nullable modifier
        if (type.IsValueType)
        {
            return $"{type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}?";
        }

        // Reference type returns nullable version
        return $"{type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}?";
    }

    /// <summary>
    /// Get the underlying type (if it is a nullable type)
    /// </summary>
    private ITypeSymbol GetUnderlyingType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol namedType && IsNullableValueType(namedType))
        {
            return namedType.TypeArguments[0];
        }

        return type;
    }

    /// <summary>
    /// Check if a property should be ignored
    /// </summary>
    private bool IsIgnoredProperty(IPropertySymbol property)
    {
        // Ignore indexer
        if (property.IsIndexer)
            return true;

        // Check the Ignore setting of the change-item property attribute.
        var alterItemAttr = GetChangeItemPropertyAttribute(property);
        
        if (alterItemAttr != null)
        {
            var ignoreValue = GetAttributeArgumentValue<bool>(alterItemAttr, "Ignore");
            if (ignoreValue)
                return true;
        }

        // Ignore properties with the [NotMapped] attribute
        var attributes = property.GetAttributes();
        if (HasAttribute(attributes, _notMappedAttributeSymbol))
            return true;

        // Ignore properties with [JsonIgnore] attribute
        if (HasAttribute(attributes, _jsonIgnoreAttributeSymbol))
            return true;

        // Ignore common base class properties
        if (IgnoredPropertyNames.Contains(property.Name))
            return true;

        return false;
    }

    private bool IsNullableValueType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol namedType &&
               namedType.IsGenericType &&
               namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
    }

    private AttributeData? GetChangeItemPropertyAttribute(IPropertySymbol property)
    {
        return _changeItemPropertyAttributeSymbol == null
            ? null
            : property.GetAttributes()
                .FirstOrDefault(attr => SymbolEquals(attr.AttributeClass, _changeItemPropertyAttributeSymbol));
    }

    private string GetPropertyDisplayName(IPropertySymbol property)
    {
        var changeItemPropertyAttribute = GetChangeItemPropertyAttribute(property);
        if (changeItemPropertyAttribute == null)
            return property.Name;

        var titleNamedArg = changeItemPropertyAttribute.NamedArguments
            .FirstOrDefault(arg => arg.Key == "Title");

        return !titleNamedArg.Equals(default(KeyValuePair<string, TypedConstant>)) &&
               titleNamedArg.Value.Value is string titleValue &&
               !string.IsNullOrEmpty(titleValue)
            ? titleValue
            : property.Name;
    }

    private static bool HasAttribute(ImmutableArray<AttributeData> attributes, INamedTypeSymbol? targetSymbol)
    {
        return targetSymbol != null && attributes.Any(attr => SymbolEquals(attr.AttributeClass, targetSymbol));
    }

    private static bool SymbolEquals(ISymbol? left, ISymbol? right)
    {
        return left != null && right != null && SymbolEqualityComparer.Default.Equals(left, right);
    }
    
    /// <summary>
    /// Get attribute parameter value
    /// </summary>
    private static T GetAttributeArgumentValue<T>(AttributeData attribute, string parameterName)
    {
        // Find named parameters
        var namedArg = attribute.NamedArguments
            .FirstOrDefault(kvp => kvp.Key == parameterName);

        if (namedArg.Value.IsNull || namedArg.Value.Value == null)
            return default(T)!;

        return (T)namedArg.Value.Value;
    }
}

/// <summary>
/// Entity analysis results
/// </summary>
internal class EntityAnalysisResult(
    INamedTypeSymbol entitySymbol,
    ImmutableList<PropertyInfo> properties)
{
    public INamedTypeSymbol EntitySymbol { get; } = entitySymbol;
    public ImmutableList<PropertyInfo> Properties { get; } = properties;
}

/// <summary>
/// Attribute information
/// </summary>
internal class PropertyInfo(
    string name,
    string propertyPath,
    string type,
    string originalType,
    bool isNullable,
    bool isOptionalNavigation,
    IPropertySymbol propertySymbol,
    string? xmlDocumentation = null,
    string? displayName = null)
{
    public string Name { get; } = name;
    public string PropertyPath { get; } = propertyPath;
    public string Type { get; } = type;
    public string OriginalType { get; } = originalType;
    public bool IsNullable { get; } = isNullable;
    public bool IsOptionalNavigation { get; } = isOptionalNavigation;
    public string? XmlDocumentation { get; } = xmlDocumentation;
    public string DisplayName { get; } = string.IsNullOrWhiteSpace(displayName) ? name : displayName!;
    public IPropertySymbol PropertySymbol { get; } = propertySymbol;
}
