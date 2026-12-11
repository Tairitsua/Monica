using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Binding;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.Services.Support;

namespace Monica.Configuration.Services;

/// <summary>Runs the configuration validation contract over CLR instances or portable schema documents.</summary>
internal sealed class ConfigurationValidator : IConfigurationValidator
{
    public IReadOnlyList<ConfigurationValidationIssue> Validate(object options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var type = options.GetType();
        var key = type.GetCustomAttribute<ConfigurationAttribute>()?.DefinitionKey ?? type.FullName;
        var issues = new List<ConfigurationValidationIssue>();
        Walk(options, type, LogicalPath.Root, null, issues, new HashSet<object>(ReferenceEqualityComparer.Instance));
        return issues.Select(issue => issue with { DefinitionKey = key }).ToArray();
    }

    internal IReadOnlyList<ConfigurationValidationIssue> ValidateFragment(
        ConfigurationDefinition definition, LogicalPath path, ConfigurationMutationKind kind, string json)
    {
        var issues = new List<ConfigurationValidationIssue>();
        var node = definition.Root;
        var currentPath = LogicalPath.Root;
        foreach (var segment in path.Segments)
        {
            currentPath = currentPath.Append(segment);
            var next = ConfigurationSchemaNavigator.ResolveNode(node, new LogicalPath([segment]));
            if (next is null || segment is ListIndexSegment
                || segment is ListItemKeySegment && node.ListTemplate?.SupportsPerItemMutation != true)
            {
                Add(issues, currentPath, segment is PropertySegment && next is null
                    ? ConfigurationValidationIssueCode.UnknownProperty : ConfigurationValidationIssueCode.InvalidPath,
                    $"Unknown or unsupported configuration path '{currentPath}'.",
                    new() { PropertyName = segment.Value });
                break;
            }
            if (segment is DictionaryKeySegment key)
                ValidateKey(node.DictionaryTemplate!, key.Key, currentPath, issues);
            if (segment is ListItemKeySegment itemKey && (string.IsNullOrWhiteSpace(itemKey.ItemKey) || itemKey.ItemKey.Contains(':')))
                Add(issues, currentPath, ConfigurationValidationIssueCode.InvalidKey, "The list item key must be non-empty and cannot contain ':'.");
            node = next;
        }

        if (issues.Count == 0 && kind == ConfigurationMutationKind.Set)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                WalkJson(node, document.RootElement, path, fragment: true, issues);
            }
            catch (JsonException exception)
            {
                Add(issues, path, ConfigurationValidationIssueCode.InvalidType, exception.Message);
            }
        }
        return issues.Select(issue => issue with { DefinitionKey = definition.DefinitionKey }).ToArray();
    }

    internal IReadOnlyList<ConfigurationValidationIssue> ValidatePortable(ConfigurationDefinition definition, string json)
    {
        using var document = JsonDocument.Parse(json);
        var issues = new List<ConfigurationValidationIssue>();
        WalkJson(definition.Root, document.RootElement, LogicalPath.Root, fragment: false, issues);
        return issues.Select(issue => issue with { DefinitionKey = definition.DefinitionKey }).ToArray();
    }

    private static void Walk(object? value, Type type, LogicalPath path, OptionSettingAttribute? setting,
        List<ConfigurationValidationIssue> issues, HashSet<object> ancestors)
    {
        if (value is null) return;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
        {
            if (!Enum.IsDefined(type, value))
                Add(issues, path, ConfigurationValidationIssueCode.AllowedValues, "The value must be a declared enum member.",
                    new() { AllowedValues = Enum.GetNames(type) });
            return;
        }
        if (MonicaConfigurationBinder.IsScalar(type)) return;
        if (!ancestors.Add(value))
            throw new InvalidOperationException($"Configuration objects must be acyclic (path '{path}').");

        try
        {
            if (ConfigurationLocalDefinitionDescriptor.FindGeneric(type, typeof(IDictionary<,>)) is { } dictionary)
            {
                foreach (var entry in (IEnumerable)value)
                {
                    var entryType = entry!.GetType();
                    var key = Convert.ToString(entryType.GetProperty("Key")!.GetValue(entry), CultureInfo.InvariantCulture)!;
                    var itemPath = path.Append(new DictionaryKeySegment(key));
                    if (key.Contains(':'))
                        Add(issues, itemPath, ConfigurationValidationIssueCode.InvalidKey, "Dictionary keys cannot contain ':'.");
                    Walk(entryType.GetProperty("Value")!.GetValue(entry), dictionary.GetGenericArguments()[1], itemPath, null, issues, ancestors);
                }
                return;
            }
            if (value is IEnumerable items && ConfigurationLocalDefinitionDescriptor.FindGeneric(type, typeof(IEnumerable<>)) is { } enumerable)
            {
                var itemType = enumerable.GetGenericArguments()[0];
                var scalar = MonicaConfigurationBinder.IsScalar(Nullable.GetUnderlyingType(itemType) ?? itemType);
                var keyProperty = scalar ? null : GetProperties(itemType).FirstOrDefault(property =>
                    property.GetCustomAttribute<OptionSettingAttribute>()?.IsListItemKey == true);
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var values = new HashSet<object?>();
                var index = 0;
                foreach (var item in items)
                {
                    var itemPath = path.Append(new ListIndexSegment(index++));
                    if (scalar && setting?.AllowDuplicateListItems != true && !values.Add(item))
                        Add(issues, itemPath, ConfigurationValidationIssueCode.DuplicateItem, "Duplicate list item.");
                    if (keyProperty is not null)
                    {
                        var key = item is null ? null : Convert.ToString(keyProperty.GetValue(item), CultureInfo.InvariantCulture);
                        if (string.IsNullOrWhiteSpace(key))
                            Add(issues, itemPath, ConfigurationValidationIssueCode.InvalidKey, "The list item key is required.",
                                new() { PropertyName = Name(keyProperty) });
                        else
                        {
                            itemPath = path.Append(new ListItemKeySegment(key));
                            if (!keys.Add(key))
                                Add(issues, itemPath, ConfigurationValidationIssueCode.DuplicateItem, $"Duplicate list item key '{key}'.",
                                    new() { PropertyName = Name(keyProperty) });
                        }
                    }
                    Walk(item, itemType, itemPath, null, issues, ancestors);
                }
                return;
            }

            var properties = GetProperties(type);
            var objectContext = new ValidationContext(value);
            foreach (var attribute in type.GetCustomAttributes<ValidationAttribute>(inherit: true))
                RunAttribute(attribute, value, objectContext, path, issues);
            foreach (var property in properties)
            {
                var propertyValue = property.GetValue(value);
                var propertyPath = path.Append(new PropertySegment(Name(property)));
                var context = new ValidationContext(value) { MemberName = property.Name };
                foreach (var attribute in property.GetCustomAttributes<ValidationAttribute>(inherit: true))
                    RunAttribute(attribute, propertyValue, context, propertyPath, issues);
                Walk(propertyValue, property.PropertyType, propertyPath,
                    property.GetCustomAttribute<OptionSettingAttribute>(), issues, ancestors);
            }
            if (value is IValidatableObject validatable)
            {
                foreach (var result in validatable.Validate(objectContext))
                {
                    if (result is null) continue;
                    var paths = result.MemberNames.Select(member =>
                        path.Append(new PropertySegment(properties.FirstOrDefault(property => property.Name == member) is { } property
                            ? Name(property) : member))).ToArray();
                    if (paths.Length == 0) paths = [path];
                    issues.Add(new ConfigurationValidationIssue
                    {
                        LogicalPath = paths[0],
                        LogicalPaths = paths,
                        Code = ConfigurationValidationIssueCode.ObjectRule,
                        Message = result.ErrorMessage ?? "The configuration object is invalid."
                    });
                }
            }
        }
        finally { ancestors.Remove(value); }
    }

    private static PropertyInfo[] GetProperties(Type type) => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => property.GetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0).ToArray();

    private static string Name(PropertyInfo property) =>
        property.GetCustomAttribute<ConfigurationKeyNameAttribute>()?.Name ?? property.Name;

    private static void RunAttribute(ValidationAttribute attribute, object? value, ValidationContext context,
        LogicalPath path, List<ConfigurationValidationIssue> issues)
    {
        var result = attribute.GetValidationResult(value, context);
        if (result is null) return;
        var (code, parameters) = attribute switch
        {
            RequiredAttribute => (ConfigurationValidationIssueCode.Required, new ConfigurationValidationIssueParameters()),
            RangeAttribute range => (ConfigurationValidationIssueCode.Range, new() { Min = range.Minimum, Max = range.Maximum }),
            RegularExpressionAttribute regex => (ConfigurationValidationIssueCode.Regex, new() { Pattern = regex.Pattern }),
            MinLengthAttribute min => (ConfigurationValidationIssueCode.MinLength, new() { Length = min.Length, Min = min.Length }),
            MaxLengthAttribute max => (ConfigurationValidationIssueCode.MaxLength, new() { Length = max.Length, Max = max.Length }),
            StringLengthAttribute length when value is string text && text.Length < length.MinimumLength =>
                (ConfigurationValidationIssueCode.MinLength, new() { Length = length.MinimumLength, Min = length.MinimumLength }),
            StringLengthAttribute length => (ConfigurationValidationIssueCode.MaxLength, new() { Length = length.MaximumLength, Max = length.MaximumLength }),
            AllowedValuesAttribute allowed => (ConfigurationValidationIssueCode.AllowedValues,
                new() { AllowedValues = allowed.Values.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").ToArray() }),
            _ => (ConfigurationValidationIssueCode.ObjectRule, new())
        };
        Add(issues, path, code, result.ErrorMessage ?? "The configuration value is invalid.", parameters);
    }

    private static void WalkJson(ConfigurationNodeDefinition node, JsonElement value, LogicalPath path,
        bool fragment, List<ConfigurationValidationIssue> issues)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (value.ValueKind == JsonValueKind.Null && !node.IsNullable)
                Add(issues, path, ConfigurationValidationIssueCode.InvalidType, "Null is not allowed for this value.");
            if (!fragment && node.ValidationRules.OfType<RequiredRule>().FirstOrDefault() is { } required)
                Add(issues, path, ConfigurationValidationIssueCode.Required, required.ErrorMessage ?? "A value is required.");
            return;
        }
        if (!MatchesType(node, value))
        {
            var expected = node.ValueKind?.ToString() ?? node.NodeKind.ToString();
            Add(issues, path, ConfigurationValidationIssueCode.InvalidType, $"Expected {expected}.", new() { ExpectedType = expected });
            return;
        }

        if (!fragment) ValidateRules(node, value, path, issues);
        if (node.NodeKind == ConfigurationNodeKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
            {
                var childPath = path.Append(new PropertySegment(property.Name));
                if (!names.Add(property.Name) && fragment)
                    Add(issues, childPath, ConfigurationValidationIssueCode.DuplicateProperty, $"Duplicate property '{property.Name}'.",
                        new() { PropertyName = property.Name });
                var child = node.Children.FirstOrDefault(child => string.Equals(child.Name, property.Name, StringComparison.OrdinalIgnoreCase));
                if (child is not null) WalkJson(child, property.Value, path.Append(new PropertySegment(child.Name)), fragment, issues);
                else if (fragment) Add(issues, childPath, ConfigurationValidationIssueCode.UnknownProperty,
                    $"Unknown property '{property.Name}'.", new() { PropertyName = property.Name });
            }
            if (!fragment)
                foreach (var child in node.Children.Where(child => !names.Contains(child.Name)))
                    WalkJson(child, default, path.Append(new PropertySegment(child.Name)), false, issues);
        }
        else if (node.DictionaryTemplate is { } dictionary)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
            {
                var childPath = path.Append(new DictionaryKeySegment(property.Name));
                if (!keys.Add(property.Name))
                    Add(issues, childPath, ConfigurationValidationIssueCode.DuplicateProperty, $"Duplicate dictionary key '{property.Name}'.");
                ValidateKey(dictionary, property.Name, childPath, issues);
                WalkJson(dictionary.ValueTemplate, property.Value, childPath, fragment, issues);
            }
        }
        else if (node.ListTemplate is { } list)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var values = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var itemPath = path.Append(new ListIndexSegment(index++));
                if (!fragment || list.ItemTemplate.NodeKind == ConfigurationNodeKind.Scalar)
                {
                    if (list.ItemTemplate.NodeKind == ConfigurationNodeKind.Scalar && !list.AllowDuplicateItems
                        && !values.Add(item.ToString()))
                        Add(issues, itemPath, ConfigurationValidationIssueCode.DuplicateItem, "Duplicate list item.");
                    if (!fragment && list.ItemKeyPropertyName is { } keyName)
                    {
                        var key = item.ValueKind == JsonValueKind.Object
                            ? item.EnumerateObject().FirstOrDefault(property => string.Equals(property.Name, keyName, StringComparison.OrdinalIgnoreCase)).Value
                            : default;
                        if (key.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || string.IsNullOrWhiteSpace(key.ToString()))
                            Add(issues, itemPath, ConfigurationValidationIssueCode.InvalidKey, "The list item key is required.", new() { PropertyName = keyName });
                        else
                        {
                            itemPath = path.Append(new ListItemKeySegment(key.ToString()));
                            if (!keys.Add(key.ToString()))
                                Add(issues, itemPath, ConfigurationValidationIssueCode.DuplicateItem, $"Duplicate list item key '{key}'.");
                        }
                    }
                }
                WalkJson(list.ItemTemplate, item, itemPath, fragment, issues);
            }
        }
        else if (node.ValueKind == ConfigurationValueKind.Enum && !node.TryNormalizeEnumDisplayValue(value.ToString(), out _))
            Add(issues, path, ConfigurationValidationIssueCode.AllowedValues, "The value must be a declared enum member.",
                new() { AllowedValues = node.EnumValues.Select(member => member.Name).ToArray() });
    }

    private static bool MatchesType(ConfigurationNodeDefinition node, JsonElement value)
    {
        if (node.NodeKind is ConfigurationNodeKind.Object or ConfigurationNodeKind.Dictionary)
            return value.ValueKind == JsonValueKind.Object;
        if (node.NodeKind == ConfigurationNodeKind.List) return value.ValueKind == JsonValueKind.Array;

        var type = ConfigurationDefinitionSchemaCodec.ToCompactClrTypeName(node.ClrTypeName);
        if (type.StartsWith("System.Nullable<", StringComparison.Ordinal)) type = type[16..^1];

        return node.ValueKind switch
        {
            ConfigurationValueKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            ConfigurationValueKind.Integer => value.ValueKind == JsonValueKind.Number && FitsInteger(type, value),
            ConfigurationValueKind.Decimal => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            ConfigurationValueKind.Floating => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
                && double.IsFinite(number) && (type != "System.Single" || number is >= -float.MaxValue and <= float.MaxValue),
            ConfigurationValueKind.Enum => value.ValueKind is JsonValueKind.String or JsonValueKind.Number,
            ConfigurationValueKind.DateTime => value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            ConfigurationValueKind.TimeSpan => value.ValueKind == JsonValueKind.String && TimeSpan.TryParse(value.GetString(), CultureInfo.InvariantCulture, out _),
            ConfigurationValueKind.Uri => value.ValueKind == JsonValueKind.String && Uri.TryCreate(value.GetString(), UriKind.RelativeOrAbsolute, out _),
            ConfigurationValueKind.String when type == "System.Guid" => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out _),
            ConfigurationValueKind.String when type == "System.Char" => value.ValueKind == JsonValueKind.String && value.GetString()!.Length == 1,
            ConfigurationValueKind.Json => true,
            _ => value.ValueKind == JsonValueKind.String
        };
    }

    private static bool FitsInteger(string type, JsonElement value) => type switch
    {
        "System.Byte" => value.TryGetByte(out _),
        "System.SByte" => value.TryGetSByte(out _),
        "System.Int16" => value.TryGetInt16(out _),
        "System.UInt16" => value.TryGetUInt16(out _),
        "System.Int32" => value.TryGetInt32(out _),
        "System.UInt32" => value.TryGetUInt32(out _),
        "System.Int64" => value.TryGetInt64(out _),
        "System.UInt64" => value.TryGetUInt64(out _),
        _ => value.TryGetInt64(out _) || value.TryGetUInt64(out _)
    };

    private static void ValidateKey(ConfigurationDictionaryTemplate dictionary, string key, LogicalPath path,
        List<ConfigurationValidationIssue> issues)
    {
        if (dictionary.DisallowColonInKey && (key.Contains(':') || key.Length == 0)
            || dictionary.KeyRegexPattern is { } pattern && !Regex.IsMatch(key, pattern)
            || dictionary.KeyKind == ConfigurationValueKind.Enum && !dictionary.KeyEnumValues.Any(member =>
                string.Equals(member.Name, key, StringComparison.OrdinalIgnoreCase) || member.Value == key)
            || dictionary.KeyKind == ConfigurationValueKind.Integer && !long.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            Add(issues, path, ConfigurationValidationIssueCode.InvalidKey, $"Invalid dictionary key '{key}'.");
    }

    private static void ValidateRules(ConfigurationNodeDefinition node, JsonElement value, LogicalPath path,
        List<ConfigurationValidationIssue> issues)
    {
        var length = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!.Length,
            JsonValueKind.Array => value.GetArrayLength(),
            JsonValueKind.Object => value.EnumerateObject().Count(),
            _ => 0
        };
        foreach (var rule in node.ValidationRules)
        {
            switch (rule)
            {
                case RequiredRule when value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()):
                    Add(issues, path, ConfigurationValidationIssueCode.Required, rule.ErrorMessage ?? "A value is required.");
                    break;
                case RangeRule range when value.ValueKind == JsonValueKind.Number
                    && value.TryGetDecimal(out var number) && (number < range.Min || number > range.Max):
                    Add(issues, path, ConfigurationValidationIssueCode.Range, rule.ErrorMessage ?? $"The value must be between {range.Min} and {range.Max}.",
                        new() { Min = range.Min, Max = range.Max });
                    break;
                case RegexRule regex when value.ValueKind == JsonValueKind.String && length > 0
                    && !Regex.IsMatch(value.GetString()!, $"\\A(?:{regex.Pattern})\\z"):
                    Add(issues, path, ConfigurationValidationIssueCode.Regex, rule.ErrorMessage ?? "The value does not match the required pattern.",
                        new() { Pattern = regex.Pattern });
                    break;
                case MinLengthRule min when length < min.Min:
                    Add(issues, path, ConfigurationValidationIssueCode.MinLength, rule.ErrorMessage ?? $"Minimum length is {min.Min}.",
                        new() { Length = min.Min, Min = min.Min });
                    break;
                case MaxLengthRule max when max.Max >= 0 && length > max.Max:
                    Add(issues, path, ConfigurationValidationIssueCode.MaxLength, rule.ErrorMessage ?? $"Maximum length is {max.Max}.",
                        new() { Length = max.Max, Max = max.Max });
                    break;
                case AllowedValuesRule allowed when node.ValueKind != ConfigurationValueKind.Enum && !allowed.Values.Contains(value.ToString(), StringComparer.Ordinal):
                    Add(issues, path, ConfigurationValidationIssueCode.AllowedValues, rule.ErrorMessage ?? "The value is not allowed.",
                        new() { AllowedValues = allowed.Values });
                    break;
            }
        }
    }

    internal static ConfigurationValidationIssue InvalidType(string definitionKey, LogicalPath path, string message) => new()
    {
        DefinitionKey = definitionKey, LogicalPath = path, Code = ConfigurationValidationIssueCode.InvalidType, Message = message
    };

    private static void Add(List<ConfigurationValidationIssue> issues, LogicalPath path,
        ConfigurationValidationIssueCode code, string message, ConfigurationValidationIssueParameters? parameters = null) =>
        issues.Add(new ConfigurationValidationIssue { LogicalPath = path, Code = code, Message = message, Parameters = parameters ?? new() });
}
