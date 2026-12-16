using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.Serialization;
using Monica.Configuration.UI.Localization;

namespace Monica.Configuration.UI.Support;

internal static class ConfigurationScalarValueCodec
{
    public static ConfigurationScalarValueResult ConvertDisplayValue(
        ConfigurationNodeDefinition node, string? displayValue,
        IStringLocalizer<ConfigurationUIResource> localizer, string? rawJson = null)
    {
        var value = NormalizeDisplayValue(node, displayValue ?? string.Empty);
        if (rawJson is null && string.IsNullOrWhiteSpace(value)
            && node.ValueKind is ConfigurationValueKind.Integer or ConfigurationValueKind.Decimal
                or ConfigurationValueKind.Floating or ConfigurationValueKind.TimeSpan or ConfigurationValueKind.DateTime)
            rawJson = "null";

        if (rawJson is null && ValidateDisplayValue(node, value, localizer) is { } error)
            return ConfigurationScalarValueResult.Invalid(value, error);

        var json = rawJson ?? CreateDefaultStoredJson(node, value);
        try
        {
            using var document = JsonDocument.Parse(json);
            return ConfigurationScalarValueResult.Valid(ConfigurationStoredValue.FromJson(json), value);
        }
        catch (JsonException exception)
        {
            return ConfigurationScalarValueResult.Invalid(value, localizer["ImportExport:Diagnostics:InvalidJson", exception.Message]);
        }
    }

    // Conversion checks keep editable text representable as JSON. Runtime validation owns the rules.
    public static string? ValidateDisplayValue(ConfigurationNodeDefinition node, string? value,
        IStringLocalizer<ConfigurationUIResource> localizer)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return ValidateValueKind(node, value, localizer);
    }

    public static IReadOnlyList<string> GetAllowedValues(ConfigurationNodeDefinition node)
    {
        return node.ValidationRules.OfType<AllowedValuesRule>().FirstOrDefault()?.Values
               ?? ExtractRegexEnumValues(node);
    }

    public static string NormalizeDisplayValue(ConfigurationNodeDefinition node, string displayValue)
    {
        if (node.ValueKind == ConfigurationValueKind.Enum
            && node.TryNormalizeEnumDisplayValue(displayValue, out var enumDisplayValue))
        {
            return enumDisplayValue;
        }

        if (node.IsRegexPatternText)
        {
            return ConfigurationRegexTextCodec.NormalizePattern(displayValue);
        }

        return node.ValueKind == ConfigurationValueKind.TimeSpan && ConfigurationScalarTextCodec.TryParseTimeSpan(displayValue, out var value)
            ? ConfigurationScalarTextCodec.FormatTimeSpan(value)
            : displayValue;
    }

    public static string CreateDefaultStoredJson(ConfigurationNodeDefinition node, string displayValue)
    {
        return node.ValueKind switch
        {
            ConfigurationValueKind.Boolean when bool.TryParse(displayValue, out var boolValue) =>
                boolValue ? "true" : "false",
            ConfigurationValueKind.Integer when long.TryParse(displayValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integerValue) =>
                integerValue.ToString(CultureInfo.InvariantCulture),
            ConfigurationValueKind.Decimal or ConfigurationValueKind.Floating
                when decimal.TryParse(displayValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalValue) =>
                decimalValue.ToString(CultureInfo.InvariantCulture),
            ConfigurationValueKind.DateTime when DateTime.TryParse(displayValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dateTimeValue) =>
                JsonSerializer.Serialize(dateTimeValue.ToString("O", CultureInfo.InvariantCulture)),
            ConfigurationValueKind.TimeSpan when ConfigurationScalarTextCodec.TryParseTimeSpan(displayValue, out var timeSpanValue) =>
                ConfigurationScalarTextCodec.ToTimeSpanJson(timeSpanValue),
            ConfigurationValueKind.Enum =>
                JsonSerializer.Serialize(displayValue),
            ConfigurationValueKind.Json when !string.IsNullOrWhiteSpace(displayValue) =>
                displayValue,
            _ => JsonSerializer.Serialize(displayValue)
        };
    }

    private static string? ValidateValueKind(
        ConfigurationNodeDefinition node,
        string value,
        IStringLocalizer<ConfigurationUIResource> localizer)
    {
        return node.ValueKind switch
        {
            ConfigurationValueKind.Boolean when !bool.TryParse(value, out _) =>
                localizer["ImportExport:Diagnostics:ExpectedBoolean"].Value,
            ConfigurationValueKind.TimeSpan when !ConfigurationScalarTextCodec.TryParseTimeSpan(value, out _) =>
                localizer["State:Editor:InvalidTimeSpan"].Value,
            ConfigurationValueKind.DateTime when !DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out _) =>
                localizer["ImportExport:Diagnostics:ExpectedDateTime"].Value,
            ConfigurationValueKind.Integer when !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) =>
                localizer["ImportExport:Diagnostics:ExpectedInteger"].Value,
            ConfigurationValueKind.Decimal or ConfigurationValueKind.Floating
                when !decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) =>
                localizer["ImportExport:Diagnostics:ExpectedNumber"].Value,
            _ => null
        };
    }

    private static IReadOnlyList<string> ExtractRegexEnumValues(ConfigurationNodeDefinition node)
    {
        var pattern = node.ValidationRules.OfType<RegexRule>().FirstOrDefault()?.Pattern;
        if (string.IsNullOrWhiteSpace(pattern) || !pattern.StartsWith("^(", StringComparison.Ordinal) || !pattern.EndsWith(")$", StringComparison.Ordinal))
        {
            return [];
        }

        return pattern[2..^2]
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ConfigurationRegexTextCodec.DecodeRegexUnicodeEscapes)
            .ToArray();
    }
}

internal sealed record ConfigurationScalarValueResult
{
    public required bool IsValid { get; init; }

    public ConfigurationStoredValue? StoredValue { get; init; }

    public required string DisplayValue { get; init; }

    public string? ValidationError { get; init; }

    public static ConfigurationScalarValueResult Valid(ConfigurationStoredValue storedValue, string displayValue)
    {
        return new ConfigurationScalarValueResult
        {
            IsValid = true,
            StoredValue = storedValue,
            DisplayValue = displayValue
        };
    }

    public static ConfigurationScalarValueResult Invalid(string displayValue, string validationError)
    {
        return new ConfigurationScalarValueResult
        {
            IsValid = false,
            DisplayValue = displayValue,
            ValidationError = validationError
        };
    }
}
