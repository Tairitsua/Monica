using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.Core.Diagnostics;

/// <summary>Owns the traversal state for one diagnostic snapshot.</summary>
internal sealed class DiagnosticJsonWriter(Utf8JsonWriter writer, DiagnosticFormatOptions limits, JsonSerializerOptions options)
{
    private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);
    private int _depth;

    public void WriteValue(object? value)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        if (OutputLimitExceeded)
        {
            WriteSkippedValue(value.GetType(), "OUTPUT_SIZE_LIMIT_EXCEEDED");
            return;
        }

        if (_depth >= limits.MaxDepth)
        {
            WriteSkippedValue(value.GetType(), "MAX_DEPTH_EXCEEDED");
            return;
        }

        var type = value.GetType();

        // JsonElement needs the same collection, property, string, and depth limits as object graphs.
        if (value is JsonElement jsonElement)
        {
            WriteJsonElement(jsonElement);
            return;
        }

        if (ShouldSkipType(type))
        {
            WriteSkippedValue(type, "UNSUPPORTED_TYPE");
            return;
        }

        var tracked = !type.IsValueType;
        if (tracked && !_ancestors.Add(value))
        {
            WriteSkippedValue(type, "CIRCULAR_REFERENCE");
            return;
        }

        try
        {
            if (TryWriteSpecialType(value, type))
            {
                return;
            }

            // Only scalar framework values bypass graph traversal. Complex values must honor
            // MaxProperties, MaxCollectionItems, MaxStringLength, and cycle tracking.
            if (IsSimpleValue(type) && TryWriteScalar(value, type))
            {
                return;
            }

            WriteObjectProperties(value, type);
        }
        finally
        {
            if (tracked)
            {
                _ancestors.Remove(value);
            }
        }
    }

    private bool OutputLimitExceeded => writer.BytesPending + writer.BytesCommitted > limits.MaxOutputSizeBytes;

    private static bool ShouldSkipType(Type type)
    {
        // Skip types by namespace - these often have circular references or are not meaningful to serialize
        var ns = type.Namespace;
        if (ns != null)
        {
            if (ns.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)) return true;
            if (ns.StartsWith("Microsoft.Extensions.Primitives", StringComparison.Ordinal)) return true;
            if (ns.StartsWith("System.IO.", StringComparison.Ordinal) && !type.Name.Contains("Exception")) return true;
            if (ns.StartsWith("System.Threading.", StringComparison.Ordinal)) return true;
            if (ns.StartsWith("System.Net.", StringComparison.Ordinal) && !type.Name.Contains("Exception")) return true;
            if (ns.StartsWith("System.Security.", StringComparison.Ordinal)) return true;
            if (ns.StartsWith("System.Runtime.", StringComparison.Ordinal)) return true;
        }

        // Skip specific problematic types
        if (typeof(Stream).IsAssignableFrom(type)) return true;
        if (typeof(Task).IsAssignableFrom(type)) return true;
        if (typeof(CancellationToken) == type) return true;
        if (typeof(CancellationTokenSource).IsAssignableFrom(type)) return true;
        if (typeof(WaitHandle).IsAssignableFrom(type)) return true;
        if (typeof(Delegate).IsAssignableFrom(type) && type != typeof(Delegate)) return false; // Delegate is handled specially
        if (typeof(IServiceProvider).IsAssignableFrom(type)) return true;
        if (typeof(IAsyncDisposable).IsAssignableFrom(type) && !typeof(Exception).IsAssignableFrom(type)) return true;

        return false;
    }

    private bool TryWriteSpecialType(object value, Type type)
    {
        if (value is Type typeValue)
        {
            WriteTypeInfo(typeValue);
            return true;
        }

        if (value is MemberInfo memberInfo)
        {
            WriteMemberInfo(memberInfo);
            return true;
        }

        if (value is Delegate del)
        {
            WriteDelegateInfo(del);
            return true;
        }

        if (value is Exception ex)
        {
            WriteException(ex);
            return true;
        }

        if (value is string str && str.Length > limits.MaxStringLength)
        {
            writer.WriteStringValue(str.Substring(0, limits.MaxStringLength) + $"...[TRUNCATED, total length: {str.Length}]");
            return true;
        }

        if (value is byte[] bytes)
        {
            if (bytes.Length > 1000)
            {
                writer.WriteStringValue($"[byte[{bytes.Length}] - too large to display]");
            }
            else
            {
                writer.WriteStringValue(Convert.ToBase64String(bytes));
            }
            return true;
        }

        return false;
    }

    private void WriteJsonElement(JsonElement element)
    {
        if (OutputLimitExceeded)
        {
            WriteSkippedValue(typeof(JsonElement), "OUTPUT_SIZE_LIMIT_EXCEEDED");
            return;
        }

        if (_depth >= limits.MaxDepth)
        {
            WriteSkippedValue(typeof(JsonElement), "MAX_DEPTH_EXCEEDED");
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                _depth++;
                try
                {
                    writer.WriteStartObject();
                    var propertyCount = 0;
                    foreach (var property in element.EnumerateObject())
                    {
                        if (propertyCount >= limits.MaxProperties || OutputLimitExceeded)
                        {
                            writer.WriteString("$truncated", $"property limit: {limits.MaxProperties}");
                            break;
                        }

                        writer.WritePropertyName(property.Name);
                        WriteJsonElement(property.Value);
                        propertyCount++;
                    }
                    writer.WriteEndObject();
                }
                finally
                {
                    _depth--;
                }
                return;
            case JsonValueKind.Array:
                _depth++;
                try
                {
                    writer.WriteStartArray();
                    var itemCount = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        if (itemCount >= limits.MaxCollectionItems || OutputLimitExceeded)
                        {
                            writer.WriteStringValue($"...[TRUNCATED, showing first {limits.MaxCollectionItems} items]");
                            break;
                        }

                        WriteJsonElement(item);
                        itemCount++;
                    }
                    writer.WriteEndArray();
                }
                finally
                {
                    _depth--;
                }
                return;
            case JsonValueKind.String:
                writer.WriteStringValue(TruncateString(element.GetString(), limits.MaxStringLength));
                return;
            case JsonValueKind.Number:
                var number = element.GetRawText();
                if (number.Length <= limits.MaxStringLength)
                {
                    writer.WriteRawValue(number);
                }
                else
                {
                    writer.WriteStringValue(TruncateString(number, limits.MaxStringLength));
                }
                return;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                return;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                return;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(element), element.ValueKind, "Unknown JSON value kind.");
        }
    }

    private static bool IsSimpleValue(Type type)
    {
        return type.IsEnum ||
               Type.GetTypeCode(type) != TypeCode.Object ||
               type == typeof(Guid) ||
               type == typeof(DateTimeOffset) ||
               type == typeof(DateOnly) ||
               type == typeof(TimeOnly) ||
               type == typeof(TimeSpan);
    }

    private void WriteTypeInfo(Type type)
    {
        writer.WriteStartObject();
        writer.WriteString("$type", "Type");
        writer.WriteString("Name", type.Name);
        writer.WriteString("FullName", type.FullName);
        writer.WriteBoolean("IsGenericType", type.IsGenericType);
        if (type.IsGenericType)
        {
            writer.WritePropertyName("GenericArguments");
            writer.WriteStartArray();
            foreach (var arg in type.GetGenericArguments())
            {
                writer.WriteStringValue(arg.Name);
            }
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private void WriteMemberInfo(MemberInfo memberInfo)
    {
        writer.WriteStartObject();
        writer.WriteString("$type", memberInfo.MemberType.ToString());
        writer.WriteString("Name", memberInfo.Name);
        writer.WriteString("DeclaringType", memberInfo.DeclaringType?.FullName);

        if (memberInfo is MethodInfo method)
        {
            writer.WriteString("ReturnType", method.ReturnType.Name);
            writer.WritePropertyName("Parameters");
            writer.WriteStartArray();
            foreach (var param in method.GetParameters())
            {
                writer.WriteStringValue($"{param.ParameterType.Name} {param.Name}");
            }
            writer.WriteEndArray();
        }
        else if (memberInfo is PropertyInfo prop)
        {
            writer.WriteString("PropertyType", prop.PropertyType.Name);
        }
        else if (memberInfo is FieldInfo field)
        {
            writer.WriteString("FieldType", field.FieldType.Name);
        }

        writer.WriteEndObject();
    }

    private void WriteDelegateInfo(Delegate del)
    {
        writer.WriteStartObject();
        writer.WriteString("$type", "Delegate");
        writer.WriteString("Type", del.GetType().Name);
        writer.WriteString("Method", del.Method.Name);
        writer.WriteString("Target", del.Target?.GetType().Name ?? "null");
        writer.WriteEndObject();
    }

    private void WriteException(Exception ex)
    {
        _depth++;
        try
        {
            if (OutputLimitExceeded)
            {
                WriteSkippedValue(ex.GetType(), "OUTPUT_SIZE_LIMIT_EXCEEDED");
                return;
            }

            writer.WriteStartObject();
            writer.WriteString("$type", "Exception");
            writer.WriteString("Type", ex.GetType().FullName);
            writer.WriteString("Message", TruncateString(ex.Message, limits.MaxStringLength));
            writer.WriteString("StackTrace", TruncateString(ex.StackTrace, limits.MaxStringLength));
            writer.WriteString("Source", ex.Source);
            writer.WriteNumber("HResult", ex.HResult);

            if (ex.InnerException != null && _depth < limits.MaxDepth)
            {
                writer.WritePropertyName("InnerException");
                WriteValue(ex.InnerException);
            }

            // Write Data dictionary if it has entries (limited)
            if (ex.Data.Count > 0)
            {
                writer.WritePropertyName("Data");
                writer.WriteStartObject();
                var count = 0;
                foreach (DictionaryEntry entry in ex.Data)
                {
                    if (count++ >= limits.MaxCollectionItems) break;
                    var key = entry.Key?.ToString() ?? "null";
                    writer.WritePropertyName(key);
                    WriteValue(entry.Value);
                }
                if (ex.Data.Count > limits.MaxCollectionItems)
                {
                    writer.WriteString("$truncated", $"...and {ex.Data.Count - limits.MaxCollectionItems} more entries");
                }
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }
        finally
        {
            _depth--;
        }
    }

    private bool TryWriteScalar(object value, Type type)
    {
        try
        {
            // Stage scalar bytes so a failing custom converter cannot corrupt the surrounding document.
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, type, options);
            writer.WriteRawValue(bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void WriteObjectProperties(object value, Type type)
    {
        _depth++;
        try
        {
            if (OutputLimitExceeded)
            {
                WriteSkippedValue(type, "OUTPUT_SIZE_LIMIT_EXCEEDED");
                return;
            }

            if (value is IEnumerable enumerable && value is not string && value is not IDictionary)
            {
                WriteEnumerable(enumerable);
                return;
            }

            if (value is IDictionary dict)
            {
                WriteDictionary(dict);
                return;
            }

            writer.WriteStartObject();

            // Add type hint for debugging
            writer.WriteString("$type", type.Name);

            var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                .Take(limits.MaxProperties + 1)
                .ToList();

            foreach (var prop in properties.Take(limits.MaxProperties))
            {
                if (OutputLimitExceeded) break;

                // Skip properties of problematic types
                if (ShouldSkipType(prop.PropertyType))
                {
                    continue;
                }

                object? propValue;
                try
                {
                    propValue = prop.GetValue(value);
                }
                catch (Exception ex)
                {
                    writer.WritePropertyName(prop.Name);
                    writer.WriteStringValue($"[ERROR: {ex.GetType().Name}: {TruncateString(ex.Message, 200)}]");
                    continue;
                }

                if (propValue == null && options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull)
                {
                    continue;
                }

                writer.WritePropertyName(prop.Name);
                WriteValue(propValue);
            }

            if (properties.Count > limits.MaxProperties)
            {
                writer.WriteString("$truncated", $"...and more properties (limit: {limits.MaxProperties})");
            }

            writer.WriteEndObject();
        }
        finally
        {
            _depth--;
        }
    }

    private void WriteEnumerable(IEnumerable enumerable)
    {
        writer.WriteStartArray();
        var count = 0;
        foreach (var item in enumerable)
        {
            if (OutputLimitExceeded) break;

            if (count >= limits.MaxCollectionItems)
            {
                writer.WriteStringValue($"...[TRUNCATED, showing first {limits.MaxCollectionItems} items]");
                break;
            }
            WriteValue(item);
            count++;
        }
        writer.WriteEndArray();
    }

    private void WriteDictionary(IDictionary dict)
    {
        writer.WriteStartObject();
        var count = 0;
        foreach (DictionaryEntry entry in dict)
        {
            if (OutputLimitExceeded) break;

            if (count >= limits.MaxCollectionItems)
            {
                writer.WriteString("$truncated", $"...and {dict.Count - count} more entries");
                break;
            }
            var key = entry.Key?.ToString() ?? "null";
            writer.WritePropertyName(key);
            WriteValue(entry.Value);
            count++;
        }
        writer.WriteEndObject();
    }

    private void WriteSkippedValue(Type type, string reason)
    {
        writer.WriteStartObject();
        writer.WriteString("$skipped", reason);
        writer.WriteString("$type", type.FullName ?? type.Name);
        writer.WriteEndObject();
    }

    private static string? TruncateString(string? value, int maxLength)
    {
        if (value == null || value.Length <= maxLength) return value;
        return value.Substring(0, maxLength) + "...[TRUNCATED]";
    }
}
