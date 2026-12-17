using Monica.Core.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.DataChannel.Models;

/// <summary>A complete serialized value capture that retains no caller-owned object references.</summary>
/// <param name="TypeName">The value's runtime CLR type, or null for an absent value.</param>
/// <param name="Json">Indented JSON, including literal null for an absent value; null on capture failure.</param>
/// <param name="CaptureError">The getter or serialization failure, or null when capture succeeded.</param>
/// <remarks>Caller-owned mutable values require their own synchronization for atomic serialization.</remarks>
public sealed record DataChannelValueSnapshot(string? TypeName, string? Json, string? CaptureError)
{
    private static readonly JsonSerializerOptions SERIALIZER_OPTIONS = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions MESSAGE_OPTIONS = new(SERIALIZER_OPTIONS)
    {
        Converters = { new MessageValueConverter() }
    };

    internal static DataChannelValueSnapshot CaptureMessage(object? message) => Capture(message, MESSAGE_OPTIONS);

    internal static DataChannelValueSnapshot Capture(object? value) => Capture(value, SERIALIZER_OPTIONS);

    private static DataChannelValueSnapshot Capture(object? value, JsonSerializerOptions options)
    {
        var type = value?.GetType();
        try
        {
            return new(type?.GetCleanFullName(), JsonSerializer.Serialize(value, type ?? typeof(object), options), null);
        }
        catch (Exception exception)
        {
            return new(type?.GetCleanFullName(), null, exception.Message);
        }
    }

    private sealed class MessageValueConverter : JsonConverter<object>
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsInterface || typeof(Type).IsAssignableFrom(typeToConvert);

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            if (value is Type type) writer.WriteStringValue(type.GetCleanFullName());
            else JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }

        public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();
    }

    internal static DataChannelValueSnapshot Capture(Func<object?> readValue)
    {
        try { return Capture(readValue()); }
        catch (Exception exception) { return new(null, null, exception.Message); }
    }
}
