using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Monica.Core.JsonSerialization.Annotations;
using Monica.Core.JsonSerialization.Services;

namespace Monica.Core.JsonSerialization.Converters;

/// <summary>Uses declared format values for enum fields and accepts ordinary enum names and numbers.</summary>
/// <remarks>Formatted names are case-sensitive. Unrecognized text raises <see cref="JsonException"/>.</remarks>
public class EnumFormatValueJsonConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    private static readonly JsonConverter<TEnum> NUMBER_CONVERTER =
        JsonMetadataServices.GetEnumConverter<TEnum>(JsonSerializerOptions.Default);

    /// <inheritdoc />
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return NUMBER_CONVERTER.Read(ref reader, typeToConvert, options);

        if (reader.TokenType == JsonTokenType.String &&
            EnumFormatValueHelper.TryParseFormattedValue<TEnum>(reader.GetString(), out var value))
            return value;

        throw new JsonException();
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(EnumFormatValueHelper.GetFormattedValue(value));
}

/// <summary>
/// Handles enums with at least one <see cref="EnumFormatValueAttribute"/>.
/// System.Text.Json wraps the same converter for nullable values.
/// </summary>
public class EnumFormatValueJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsEnum && EnumFormatValueHelper.HasFormats(typeToConvert);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(EnumFormatValueJsonConverter<>).MakeGenericType(typeToConvert))!;
}
