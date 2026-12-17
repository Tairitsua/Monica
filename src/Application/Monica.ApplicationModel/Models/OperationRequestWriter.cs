using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monica.Core.JsonSerialization.Models;

namespace Monica.ApplicationModel.Models;

/// <summary>Per-request URL and body writer used by generated contract clients after remote routing.</summary>
public sealed class OperationRequestWriter(DateTimeWireFormat dateTimeFormat, JsonSerializerOptions json)
{
    private readonly StringBuilder _uri = new();
    private bool _hasQuery;

    /// <summary>The JSON input object, independent of any route or cancellation arguments.</summary>
    public object? Body { get; set; }

    /// <summary>Appends a prevalidated literal path segment or group of segments.</summary>
    public void Literal(string path)
    {
        if (_uri.Length > 0) _uri.Append('/');
        _uri.Append(path);
    }

    /// <summary>Appends a route value. Only a double-star catch-all preserves slash separators.</summary>
    public void Path(object? value, bool optional = false, string? fallback = null, bool preserveSlashes = false)
    {
        if (value is null && optional && fallback is null) return;
        var text = value is not null ? Format(value) : fallback
            ?? throw new InvalidOperationException("A required operation route value is missing.");
        if (preserveSlashes)
        {
            foreach (var part in text.Split('/')) Literal(EscapeSegment(part));
        }
        else Literal(EscapeSegment(text));
    }

    // A relative HttpClient URI must not select a different authority or traverse a literal path prefix.
    private static string EscapeSegment(string text) => text is "." or ".."
        ? throw new InvalidOperationException("A route value cannot be a relative path segment.")
        : Uri.EscapeDataString(text);

    /// <summary>Resolves a DTO field name using the same naming policy as the receiver.</summary>
    public string FieldName(string name) => json.PropertyNamingPolicy?.ConvertName(name) ?? name;

    /// <summary>Writes a simple query value. Missing optional values do not produce a key.</summary>
    public void Query(string name, object? value)
    {
        if (value is null) return;
        _uri.Append(_hasQuery ? '&' : '?').Append(Uri.EscapeDataString(name))
            .Append('=').Append(Uri.EscapeDataString(Format(value)));
        _hasQuery = true;
    }

    /// <summary>Formats a non-primitive query field as invariant text when convertible, otherwise as JSON.</summary>
    public void QueryField<T>(string name, T value)
    {
        if (value is null) return;
        Query(name, FieldText<T>.Converter is { } converter
            ? converter.ConvertToInvariantString(value)
            : JsonSerializer.Serialize(value, json));
    }

    /// <summary>Writes repeated keys for text values and a single JSON value for nested collections.</summary>
    public void QueryValues<T>(string name, IEnumerable<T>? values)
    {
        if (values is null) return;
        if (FieldText<T>.Converter is not { } converter)
        {
            Query(name, JsonSerializer.Serialize(values, values.GetType(), json));
            return;
        }
        foreach (var value in values)
        {
            if (value is null) continue;
            Query(name, value is DateTime or DateTimeOffset or DateOnly or TimeOnly
                ? value : converter.ConvertToInvariantString(value));
        }
    }

    // The generator already selected the query source. Only field conversion uses a type converter.
    private static class FieldText<T>
    {
        public static readonly TypeConverter? Converter = GetConverter();

        private static TypeConverter? GetConverter()
        {
            var converter = TypeDescriptor.GetConverter(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
            return converter.CanConvertFrom(typeof(string)) ? converter : null;
        }
    }

    /// <summary>Returns the escaped, relative request URI.</summary>
    public override string ToString() => _uri.ToString();

    private string Format(object value) => value switch
    {
        DateTime date => dateTimeFormat.Format(date),
        DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
