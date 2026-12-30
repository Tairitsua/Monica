using Monica.Configuration.Binding;
using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Annotations;
using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

/// <summary>
/// Reflection scanner that converts CLR options types into schema definitions.
/// </summary>
internal sealed class ConfigurationDefinitionScanner(
    ConfigurationSectionPathConvention sectionPathConvention = ConfigurationSectionPathConvention.ShortTypeName)
{
    /// <summary>
    /// Creates the persisted schema definition for a registered configuration options type.
    /// </summary>
    /// <param name="optionsType">The marked options type to inspect.</param>
    /// <returns>The discovered configuration definition.</returns>
    public ConfigurationDefinition Scan(Type optionsType)
    {
        var attribute = optionsType.GetCustomAttribute<ConfigurationAttribute>()
            ?? throw new InvalidOperationException($"Type '{optionsType.FullName}' is not marked with {nameof(ConfigurationAttribute)}.");

        var definitionKey = attribute.DefinitionKey ?? optionsType.FullName ?? optionsType.Name;
        if (!Enum.IsDefined(attribute.Kind))
            throw new InvalidOperationException($"Configuration definition '{definitionKey}' has an unsupported ownership kind.");
        if (attribute.RequiredByRoles is not null && attribute.Kind != ConfigurationKind.Startup)
            throw new InvalidOperationException($"Only Startup configuration '{definitionKey}' may declare RequiredByRoles.");
        if (attribute.Kind == ConfigurationKind.Startup && string.IsNullOrWhiteSpace(attribute.SectionPath))
            throw new InvalidOperationException($"Startup configuration definition '{definitionKey}' requires an explicit section path.");
        if (!Enum.IsDefined(attribute.ReloadBehavior))
            throw new InvalidOperationException($"Configuration definition '{definitionKey}' has an unsupported reload behavior.");
        ConfigurationBindingPlan.EnsureRootConstructible(optionsType, definitionKey);
        ConfigurationDefinitionKey.Normalize(definitionKey);
        var sectionPath = ConfigurationSectionPathResolver.Resolve(optionsType, attribute, sectionPathConvention);
        var traversal = new SchemaTraversalContext(definitionKey, attribute.Kind);
        var root = ScanNode(optionsType, optionsType.Name, LogicalPath.Root, sectionPath,
            attribute.ReloadBehavior == ConfigurationReloadBehavior.Inherit
                ? ConfigurationReloadBehavior.Unknown : attribute.ReloadBehavior, traversal);

        return new ConfigurationDefinition
        {
            Kind = attribute.Kind,
            DefinitionKey = definitionKey,
            SectionPath = sectionPath,
            DisplayName = attribute.DisplayName ?? optionsType.Name,
            Description = attribute.Description,
            ClrTypeName = optionsType.AssemblyQualifiedName ?? optionsType.FullName ?? optionsType.Name,
            FromProject = ResolveFromProject(optionsType),
            Category = attribute.Category,
            ReloadBehavior = root.ReloadBehavior,
            Root = root,
            Binding = ConfigurationBindingPlan.Build(optionsType, root)
        };
    }

    private static string ResolveFromProject(Type optionsType)
    {
        return optionsType.Assembly.GetName().Name
               ?? optionsType.Namespace
               ?? optionsType.Name;
    }

    private static ConfigurationNodeDefinition ScanNode(
        Type type,
        string name,
        LogicalPath path,
        string configurationPath,
        ConfigurationReloadBehavior inheritedReloadBehavior,
        SchemaTraversalContext traversal,
        PropertyInfo? property = null)
    {
        var nodeKind = GetNodeKind(type);
        var entered = traversal.Enter(type, nodeKind, path);
        try
        {
            MemberInfo source = property ?? (MemberInfo)type;
            var option = property?.GetCustomAttribute<OptionSettingAttribute>();
            var behavior = traversal.ResolveReloadBehavior(inheritedReloadBehavior, option, path);
            var valueKind = nodeKind == ConfigurationNodeKind.Scalar ? GetValueKind(type) : (ConfigurationValueKind?)null;
            var children = nodeKind == ConfigurationNodeKind.Object
                ? ScanObjectChildren(Nullable.GetUnderlyingType(type) ?? type, path, configurationPath, behavior, traversal)
                : [];
            var dictionary = nodeKind == ConfigurationNodeKind.Dictionary
                ? BuildDictionaryTemplate(type, path, configurationPath, behavior, traversal) : null;
            var list = nodeKind == ConfigurationNodeKind.List
                ? BuildListTemplate(type, path, configurationPath, behavior, option, traversal) : null;
            var template = dictionary?.ValueTemplate ?? list?.ItemTemplate;
            var label = property is null ? type.FullName ?? type.Name
                : $"{property.DeclaringType?.FullName ?? property.DeclaringType?.Name}.{property.Name}";
            var textSemantic = ResolveTextSemantic(option, nodeKind, valueKind, label);
            var editorHint = ResolveEditorHint(option);

            return new ConfigurationNodeDefinition
            {
                NodeKey = option?.NodeKey ?? path.ToCanonicalString(),
                Name = name,
                DisplayName = option?.DisplayName,
                Description = option?.Description,
                RelativePath = path,
                ConfigurationPath = configurationPath,
                ClrTypeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name,
                NodeKind = nodeKind,
                ValueKind = valueKind,
                IsNullable = path.Depth > 0 && IsNullable(type),
                IsSensitive = option?.IsSensitive is true,
                HasSensitiveDescendants = template?.ContainsSensitiveValue == true || children.Any(child => child.ContainsSensitiveValue),
                TextSemantic = textSemantic,
                EditorHint = editorHint,
                ReloadBehavior = behavior,
                Impact = SubtreeImpact(behavior, children, template),
                DictionaryTemplate = dictionary,
                ListTemplate = list,
                Children = children,
                ValidationRules = GetValidationRules(type, source.GetCustomAttributes<ValidationAttribute>()),
                EnumValues = GetEnumValues(type)
            };
        }
        finally
        {
            if (entered)
            {
                traversal.Exit(type);
            }
        }
    }

    private static IReadOnlyList<ConfigurationNodeDefinition> ScanObjectChildren(
        Type type,
        LogicalPath parentPath,
        string parentConfigurationPath,
        ConfigurationReloadBehavior inheritedReloadBehavior,
        SchemaTraversalContext traversal)
    {
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0)
            .ToArray();
        if (properties.GroupBy(GetConfigurationPropertyName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidOperationException($"Duplicate configuration aliases at {parentPath} in {type.FullName}.");
        if (properties.Any(property => string.IsNullOrWhiteSpace(GetConfigurationPropertyName(property))
            || GetConfigurationPropertyName(property).Contains(':')))
            throw new InvalidOperationException($"Invalid configuration alias at {parentPath} in {type.FullName}.");
        return properties
            .Select(property =>
            {
                var propertyName = GetConfigurationPropertyName(property);
                var childPath = parentPath.Append(new PropertySegment(propertyName));
                var childConfigurationPath = string.IsNullOrWhiteSpace(parentConfigurationPath)
                    ? propertyName
                    : $"{parentConfigurationPath}:{propertyName}";
                return ScanNode(property.PropertyType, propertyName, childPath, childConfigurationPath,
                    inheritedReloadBehavior, traversal, property);
            })
            .ToArray();
    }

    private static ConfigurationChangeImpact SubtreeImpact(ConfigurationReloadBehavior behavior,
        IReadOnlyList<ConfigurationNodeDefinition> children, ConfigurationNodeDefinition? template)
    {
        var impact = behavior switch
        {
            ConfigurationReloadBehavior.OnlineReloadable => ConfigurationChangeImpact.OnlineReloadable,
            ConfigurationReloadBehavior.RequiresRestart => ConfigurationChangeImpact.RestartRequired,
            _ => ConfigurationChangeImpact.NeedsReview
        };
        foreach (var child in children)
            if (child.Impact > impact) impact = child.Impact;
        return template?.Impact > impact ? template.Impact : impact;
    }

    private static ConfigurationDictionaryTemplate BuildDictionaryTemplate(
        Type dictionaryType,
        LogicalPath dictionaryPath,
        string configurationPath,
        ConfigurationReloadBehavior inheritedReloadBehavior,
        SchemaTraversalContext traversal)
    {
        var keyType = typeof(string);
        var valueType = typeof(object);
        var dictionaryInterface = GetClosedGenericInterface(dictionaryType, typeof(IDictionary<,>));
        if (dictionaryInterface is not null)
        {
            var arguments = dictionaryInterface.GetGenericArguments();
            keyType = arguments[0];
            valueType = arguments[1];
        }

        return new ConfigurationDictionaryTemplate
        {
            KeyClrTypeName = keyType.AssemblyQualifiedName ?? keyType.FullName ?? keyType.Name,
            KeyKind = GetValueKind(keyType),
            KeyEnumValues = GetEnumValues(keyType),
            KeyEnumUnderlyingClrTypeName = keyType.IsEnum ? Enum.GetUnderlyingType(keyType).FullName : null,
            ValueTemplate = ScanNode(
                valueType,
                "Value",
                dictionaryPath.Append(new DictionaryKeySegment("*")),
                string.IsNullOrWhiteSpace(configurationPath) ? "*" : $"{configurationPath}:*",
                inheritedReloadBehavior,
                traversal)
        };
    }

    private static ConfigurationListTemplate BuildListTemplate(
        Type listType,
        LogicalPath listPath,
        string configurationPath,
        ConfigurationReloadBehavior inheritedReloadBehavior,
        OptionSettingAttribute? option,
        SchemaTraversalContext traversal)
    {
        var itemType = GetEnumerableItemType(listType) ?? typeof(object);
        return new ConfigurationListTemplate
        {
            AllowDuplicateItems = option?.AllowDuplicateListItems is true,
            ItemKeyPropertyName = ResolveListItemKeyPropertyName(itemType),
            ItemTemplate = ScanNode(
                itemType,
                "Item",
                listPath.Append(new ListItemKeySegment("*")),
                string.IsNullOrWhiteSpace(configurationPath) ? "*" : $"{configurationPath}:*",
                inheritedReloadBehavior,
                traversal)
        };
    }

    private static string? ResolveListItemKeyPropertyName(Type itemType)
    {
        var keyProperties = itemType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.GetCustomAttribute<OptionSettingAttribute>()?.IsListItemKey is true)
            .ToArray();

        if (keyProperties.Length == 0)
        {
            return null;
        }

        if (keyProperties.Length > 1)
        {
            var propertyNames = string.Join(", ", keyProperties.Select(property => property.Name));
            throw new InvalidOperationException(
                $"List item type '{itemType.FullName}' declares multiple list item key properties: {propertyNames}.");
        }

        var keyProperty = keyProperties[0];
        if (keyProperty.GetMethod is null
            || !keyProperty.GetMethod.IsPublic
            || keyProperty.GetIndexParameters().Length > 0
            || GetNodeKind(keyProperty.PropertyType) != ConfigurationNodeKind.Scalar)
        {
            throw new InvalidOperationException(
                $"List item key property '{itemType.FullName}.{keyProperty.Name}' must be a public scalar property.");
        }

        return GetConfigurationPropertyName(keyProperty);
    }

    private static ConfigurationNodeKind GetNodeKind(Type type)
    {
        var actual = Nullable.GetUnderlyingType(type) ?? type;
        if (MonicaConfigurationBinder.IsScalar(actual))
        {
            return ConfigurationNodeKind.Scalar;
        }

        if (actual != typeof(string) && (typeof(IDictionary).IsAssignableFrom(actual)
            || GetClosedGenericInterface(actual, typeof(IDictionary<,>)) is not null))
        {
            return ConfigurationNodeKind.Dictionary;
        }

        if (actual != typeof(string) && typeof(IEnumerable).IsAssignableFrom(actual))
        {
            return ConfigurationNodeKind.List;
        }

        return ConfigurationNodeKind.Object;
    }

    private static Type? GetClosedGenericInterface(Type type, Type genericInterfaceDefinition)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == genericInterfaceDefinition)
        {
            return type;
        }

        return type.GetInterfaces()
            .FirstOrDefault(candidate => candidate.IsGenericType
                                         && candidate.GetGenericTypeDefinition() == genericInterfaceDefinition);
    }

    private static Type? GetEnumerableItemType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        var enumerableInterface = GetClosedGenericInterface(type, typeof(IEnumerable<>));
        return enumerableInterface?.GetGenericArguments()[0];
    }

    private static ConfigurationValueKind GetValueKind(Type type)
    {
        var actual = Nullable.GetUnderlyingType(type) ?? type;
        if (actual == typeof(bool))
        {
            return ConfigurationValueKind.Boolean;
        }

        if (actual.IsEnum)
        {
            return ConfigurationValueKind.Enum;
        }

        if (actual == typeof(decimal))
        {
            return ConfigurationValueKind.Decimal;
        }

        if (actual == typeof(float) || actual == typeof(double))
        {
            return ConfigurationValueKind.Floating;
        }

        if (actual == typeof(DateTime) || actual == typeof(DateTimeOffset))
        {
            return ConfigurationValueKind.DateTime;
        }

        if (actual == typeof(TimeSpan))
        {
            return ConfigurationValueKind.TimeSpan;
        }

        if (actual == typeof(Uri))
        {
            return ConfigurationValueKind.Uri;
        }

        if (!MonicaConfigurationBinder.IsScalar(actual))
        {
            return ConfigurationValueKind.Json;
        }

        if (actual == typeof(byte)
            || actual == typeof(short)
            || actual == typeof(int)
            || actual == typeof(long)
            || actual == typeof(sbyte)
            || actual == typeof(ushort)
            || actual == typeof(uint)
            || actual == typeof(ulong))
        {
            return ConfigurationValueKind.Integer;
        }

        return ConfigurationValueKind.String;
    }

    private static string GetConfigurationPropertyName(PropertyInfo property)
    {
        return property.GetCustomAttribute<ConfigurationKeyNameAttribute>()?.Name ?? property.Name;
    }

    private static bool IsNullable(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
    }

    private static IReadOnlyList<ConfigurationValidationRule> GetValidationRules(
        Type nodeType,
        IEnumerable<ValidationAttribute> attributes)
    {
        var rules = new List<ConfigurationValidationRule>();
        foreach (var attribute in attributes)
        {
            var rule = attribute switch
            {
                RequiredAttribute required => new RequiredRule { ErrorMessage = required.ErrorMessage },
                AllowedValuesAttribute allowed => new AllowedValuesRule(allowed.Values.Select(value =>
                    Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).ToArray()) { ErrorMessage = allowed.ErrorMessage },
                RangeAttribute range => new RangeRule(ToDecimal(range.Minimum), ToDecimal(range.Maximum)) { ErrorMessage = range.ErrorMessage },
                RegularExpressionAttribute regex => new RegexRule(ConfigurationRegexTextCodec.NormalizePattern(regex.Pattern)) { ErrorMessage = regex.ErrorMessage },
                MaxLengthAttribute max => new MaxLengthRule(max.Length) { ErrorMessage = max.ErrorMessage },
                MinLengthAttribute min => new MinLengthRule(min.Length) { ErrorMessage = min.ErrorMessage },
                StringLengthAttribute length => new MaxLengthRule(length.MaximumLength) { ErrorMessage = length.ErrorMessage },
                _ => (ConfigurationValidationRule?)null
            };
            if (rule is not null) rules.Add(rule);
            if (attribute is StringLengthAttribute { MinimumLength: > 0 } minimum)
            {
                rules.Add(new MinLengthRule(minimum.MinimumLength) { ErrorMessage = minimum.ErrorMessage });
            }
        }

        var actual = Nullable.GetUnderlyingType(nodeType) ?? nodeType;
        if (actual.IsEnum && !rules.OfType<AllowedValuesRule>().Any())
        {
            rules.Add(new AllowedValuesRule(Enum.GetNames(actual)));
        }

        return rules;
    }

    private static IReadOnlyList<ConfigurationEnumValue> GetEnumValues(Type nodeType)
    {
        var actual = Nullable.GetUnderlyingType(nodeType) ?? nodeType;
        if (!actual.IsEnum)
        {
            return [];
        }

        return Enum.GetNames(actual)
            .Select(name => new ConfigurationEnumValue
            {
                Name = name,
                Value = ToInvariantEnumNumber(Enum.Parse(actual, name))
            })
            .ToArray();
    }

    private static string ToInvariantEnumNumber(object enumValue)
    {
        var underlyingType = Enum.GetUnderlyingType(enumValue.GetType());
        var numericValue = Convert.ChangeType(enumValue, underlyingType, CultureInfo.InvariantCulture);
        return Convert.ToString(numericValue, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static decimal? ToDecimal(object? value)
    {
        if (value is null)
        {
            return null;
        }

        // RangeAttribute accepts floating-point bounds, while configuration validation stores
        // numeric limits as decimals. Treat limits beyond decimal's representable range as
        // unbounded instead of clamping to decimal boundary constants: boundary values are not
        // JSON round-trip safe (JavaScript number re-serialization overflows decimal) and
        // misrepresent developer intent as a concrete finite bound.
        if (value is double doubleValue)
        {
            if (doubleValue >= (double)decimal.MaxValue || doubleValue <= (double)decimal.MinValue)
            {
                return null;
            }
        }
        else if (value is float floatValue)
        {
            if (floatValue >= (float)decimal.MaxValue || floatValue <= (float)decimal.MinValue)
            {
                return null;
            }
        }

        return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static ConfigurationTextSemantic ResolveTextSemantic(
        OptionSettingAttribute? option,
        ConfigurationNodeKind nodeKind,
        ConfigurationValueKind? valueKind,
        string nodeLabel)
    {
        var textSemantic = option?.TextSemantic ?? ConfigurationTextSemantic.PlainText;
        if (textSemantic == ConfigurationTextSemantic.PlainText)
        {
            return ConfigurationTextSemantic.PlainText;
        }

        if (textSemantic == ConfigurationTextSemantic.RegexPattern
            && nodeKind == ConfigurationNodeKind.Scalar
            && valueKind == ConfigurationValueKind.String)
        {
            return textSemantic;
        }

        throw new InvalidOperationException(
            $"{nameof(OptionSettingAttribute.TextSemantic)}.{textSemantic} can only be used on scalar string configuration nodes. Node '{nodeLabel}' is {nodeKind}/{valueKind?.ToString() ?? "None"}.");
    }

    private static string? ResolveEditorHint(OptionSettingAttribute? option)
    {
        // Any node kind may carry a hint; the framework never interprets it and business UIs
        // decide how (or whether) to render a dedicated editor for each combination.
        var editorHint = option?.EditorHint;
        return string.IsNullOrWhiteSpace(editorHint) ? null : editorHint;
    }

    private sealed class SchemaTraversalContext(string definitionKey, ConfigurationKind kind)
    {
        public ConfigurationReloadBehavior ResolveReloadBehavior(ConfigurationReloadBehavior inherited,
            OptionSettingAttribute? option, LogicalPath path)
        {
            var declared = option?.ReloadBehavior ?? ConfigurationReloadBehavior.Inherit;
            if (!Enum.IsDefined(declared))
                throw new InvalidOperationException($"Configuration definition '{definitionKey}' has an unsupported reload behavior at '{path}'.");
            var behavior = declared == ConfigurationReloadBehavior.Inherit ? inherited : declared;
            if (kind != ConfigurationKind.Startup) return behavior;
            if (behavior == ConfigurationReloadBehavior.OnlineReloadable)
                throw new InvalidOperationException($"Startup configuration definition '{definitionKey}' must require restart at '{path}'.");
            return ConfigurationReloadBehavior.RequiresRestart;
        }

        private readonly HashSet<Type> _activeTypes = [];
        private readonly List<SchemaTraversalFrame> _ancestors = [];

        public bool Enter(Type type, ConfigurationNodeKind nodeKind, LogicalPath path)
        {
            var actualType = Nullable.GetUnderlyingType(type) ?? type;
            if (path.Depth > ConfigurationSchemaLimits.MAX_LOGICAL_DEPTH)
            {
                throw new InvalidOperationException(
                    $"Configuration schema exceeds the maximum logical depth of "
                    + $"{ConfigurationSchemaLimits.MAX_LOGICAL_DEPTH} at path '{FormatPath(path)}'. "
                    + $"CLR type chain: {FormatTypeChain(_ancestors.Append(new SchemaTraversalFrame(actualType, path)))}.");
            }

            if (nodeKind == ConfigurationNodeKind.Scalar)
            {
                return false;
            }

            if (!_activeTypes.Add(actualType))
            {
                var cycleStart = _ancestors.FindIndex(frame => frame.Type == actualType);
                var cycle = _ancestors
                    .Skip(cycleStart)
                    .Append(new SchemaTraversalFrame(actualType, path));
                throw new InvalidOperationException(
                    $"Recursive configuration schema detected at logical path '{FormatPath(path)}'. "
                    + $"CLR type chain: {FormatTypeChain(cycle)}.");
            }

            _ancestors.Add(new SchemaTraversalFrame(actualType, path));
            return true;
        }

        public void Exit(Type type)
        {
            var actualType = Nullable.GetUnderlyingType(type) ?? type;
            _ancestors.RemoveAt(_ancestors.Count - 1);
            _activeTypes.Remove(actualType);
        }

        private static string FormatTypeChain(IEnumerable<SchemaTraversalFrame> frames)
        {
            return string.Join(
                " -> ",
                frames.Select(frame => $"'{frame.Type.FullName ?? frame.Type.Name}' at '{FormatPath(frame.Path)}'"));
        }

        private static string FormatPath(LogicalPath path)
        {
            return path.Depth == 0 ? "<root>" : path.ToCanonicalString();
        }
    }

    private readonly record struct SchemaTraversalFrame(Type Type, LogicalPath Path);
}
