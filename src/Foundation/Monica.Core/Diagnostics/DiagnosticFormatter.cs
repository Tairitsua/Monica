using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Monica.Core.Diagnostics;

/// <summary>Formats an object graph as bounded diagnostic JSON for debugging and logging.</summary>
public static class DiagnosticFormatter
{
    /// <summary>Returns null for a null value. Repeated references on the current path and truncated values are marked in the output.</summary>
    /// <remarks>Intended for inspection. Use the application's serializer for transport and storage.</remarks>
    /// <param name="value">Root object to inspect.</param>
    /// <param name="limits">Traversal and output limits. Defaults to <see cref="DiagnosticFormatOptions"/>.</param>
    /// <param name="serializerOptions">Optional settings copied for this operation. The default emits indented, readable JSON.</param>
    public static string? Format<T>(T? value, DiagnosticFormatOptions? limits = null, JsonSerializerOptions? serializerOptions = null)
    {
        if (value is null) return null;
        limits ??= new DiagnosticFormatOptions();
        limits.Validate();

        var options = serializerOptions is null
            ? new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }
            : new JsonSerializerOptions(serializerOptions);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = options.WriteIndented,
            Encoder = options.Encoder
        });
        new DiagnosticJsonWriter(writer, limits, options).WriteValue(value);
        writer.Flush();
        if (buffer.WrittenCount <= limits.MaxOutputSizeBytes)
        {
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        const string truncationMarker = "{\"$truncated\":\"OUTPUT_SIZE_LIMIT_EXCEEDED\"}";
        if (Encoding.UTF8.GetByteCount(truncationMarker) <= limits.MaxOutputSizeBytes)
        {
            return truncationMarker;
        }

        return "null";
    }

    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>Renders diagnostic byte counts using powers of 1024 and up to three fractional digits.</summary>
    public static string FormatByteSize(long bytes)
    {
        double size = bytes;
        var unitIndex = 0;
        while (unitIndex < SizeUnits.Length - 1 && Math.Abs(size) >= 1024)
        {
            size /= 1024;
            unitIndex++;
        }

        return size.ToString("0.###", CultureInfo.InvariantCulture) + SizeUnits[unitIndex];
    }
}
