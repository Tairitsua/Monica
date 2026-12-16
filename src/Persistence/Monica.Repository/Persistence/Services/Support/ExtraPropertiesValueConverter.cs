using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Monica.Repository.Entity.Abstractions;

namespace Monica.Repository.Persistence.Services.Support;

internal sealed class ExtraPropertiesValueConverter() : ValueConverter<ExtraPropertyDictionary, string>(
    fields => JsonSerializer.Serialize(fields, JsonSerializerOptions.Default),
    payload => Read(payload))
{
    private static ExtraPropertyDictionary Read(string payload)
    {
        var fields = new ExtraPropertyDictionary();
        if (payload.Length == 0 || payload == "{}") return fields;

        using var document = JsonDocument.Parse(payload);
        if (document.RootElement.ValueKind == JsonValueKind.Null) return fields;
        foreach (var field in document.RootElement.EnumerateObject())
        {
            var value = field.Value;
            fields[field.Name] = value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
                JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
                JsonValueKind.Number => value.GetDouble(),
                JsonValueKind.String when value.TryGetDateTime(out var timestamp) => timestamp,
                JsonValueKind.String => value.GetString(),
                _ => value.Clone()
            };
        }

        return fields;
    }
}
