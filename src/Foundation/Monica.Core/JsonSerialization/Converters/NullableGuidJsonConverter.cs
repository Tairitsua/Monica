using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.Core.JsonSerialization.Converters;

/// <summary>Accepts JSON null or a GUID in any standard .NET format and writes UUID strings in D format.</summary>
public class NullableGuidJsonConverter : JsonConverter<Guid?>
{
    /// <inheritdoc />
    public override bool HandleNull => true;

    /// <inheritdoc />
    public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String when Guid.TryParse(reader.GetString(), out var id) => id,
            _ => throw new JsonException("Expected null or a valid UUID string.")
        };

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
    {
        if (value is { } id)
            writer.WriteStringValue(id);
        else
            writer.WriteNullValue();
    }
}
