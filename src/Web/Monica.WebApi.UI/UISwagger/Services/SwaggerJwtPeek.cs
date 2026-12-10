using System.Text.Json;

namespace Monica.WebApi.UI.UISwagger.Services;

/// <summary>Unverified JWT display claims. These values are never used for authorization decisions.</summary>
public sealed record SwaggerJwtClaims(string? Sub, string? Name, string? Role, DateTimeOffset? ExpUtc);

/// <summary>Reads the payload of a token without verifying signatures or trusting its claims.</summary>
public static class SwaggerJwtPeek
{
    public static string TrimBearer(string value)
    {
        value = value.Trim();
        while (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) value = value[7..].Trim();
        return value;
    }

    public static SwaggerJwtClaims? Decode(string value)
    {
        var parts = TrimBearer(value).Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var root = json.RootElement;
            return new(Read("sub"), Read("name"), Read("role"),
                root.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null);
            string? Read(string key) => root.TryGetProperty(key, out var claim)
                ? claim.ValueKind == JsonValueKind.Array ? string.Join(", ", claim.EnumerateArray().Select(item => item.ToString())) : claim.ToString()
                : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

