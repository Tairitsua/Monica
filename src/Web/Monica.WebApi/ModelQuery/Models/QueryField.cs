using System.Text.Json.Serialization;
using Monica.Modules;

namespace Monica.WebApi.ModelQuery.Models;

/// <summary>
/// ModelQuery field metadata.
/// </summary>
public sealed class QueryField
{
    internal QueryField(string title, string reflectionName, QueryFieldTypeInfo typeInfo,
        QueryFieldSearchInfo searchInfo, bool omitNavigationPrefix,
        IEnumerable<(string PropertyName, bool IsCollection)>? navigationProperties, string[]? queryNames)
    {
        Title = title;
        ReflectionName = reflectionName;
        TypeInfo = typeInfo;
        SearchInfo = searchInfo;
        OmitNavigationPrefix = omitNavigationPrefix;
        NavigationProperties = navigationProperties is null ? null : Array.AsReadOnly(navigationProperties.ToArray());
        PropertyPath = NavigationProperties is { Count: > 0 }
            ? string.Join('.', NavigationProperties.Select(segment => segment.PropertyName).Append(reflectionName))
            : reflectionName;
        QueryNames = Array.AsReadOnly(queryNames is { Length: > 0 } ? queryNames.ToArray() : [DefaultQueryName]);
    }
    /// <summary>
    /// Names that can be used to reference this field in query expressions.
    /// </summary>
    public IReadOnlyList<string> QueryNames { get; }

    #region Navigation

    /// <summary>
    /// Navigation-property path segments from the root model to this field,
    /// together with a flag indicating whether each segment is an <c>ICollection</c>.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<(string PropertyName, bool IsCollection)>? NavigationProperties { get; }

    [JsonInclude]
    private string? NavigationPropertiesFormat =>
        NavigationProperties is null
            ? null
            : string.Join('.', NavigationProperties.Select(p => p.IsCollection ? $"List<{p.PropertyName}>" : p.PropertyName));


    #endregion
    /// <summary>
    /// Display name of the field. Defaults to the reflected property name.
    /// </summary>
    public string Title { get; }
    /// <summary>
    /// Reflected property name.
    /// </summary>
    public string ReflectionName { get; }

    /// <summary>Full CLR path from the root model, independent of query aliases and omitted navigation prefixes.</summary>
    [JsonIgnore]
    public string PropertyPath { get; }

    /// <summary>
    /// Search configuration.
    /// </summary>
    public QueryFieldSearchInfo SearchInfo { get; }

    /// <summary>
    /// Field type metadata.
    /// </summary>
    public QueryFieldTypeInfo TypeInfo { get; }
    /// <summary>
    /// <inheritdoc cref="ModuleModelQueryOption.OmitNavigationPrefix"/>
    /// </summary>
    public bool OmitNavigationPrefix { get; }

    /// <summary>
    /// Gets the fallback query name derived from the reflected property and navigation path.
    /// Explicit query names replace this fallback and may leave it unavailable for lookup.
    /// </summary>
    public string DefaultQueryName => OmitNavigationPrefix ? ReflectionName : PropertyPath;
    public override string ToString()
    {
        var prefix = NavigationPropertiesFormat is { Length: > 0 } path ? $"{path}." : string.Empty;
        return $"{prefix}{ReflectionName}({string.Join(',', QueryNames)})[{TypeInfo}]";
    }
}
