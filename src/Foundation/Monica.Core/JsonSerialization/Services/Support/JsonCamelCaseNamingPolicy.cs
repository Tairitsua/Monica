using System.Text.Json;

namespace Monica.Core.JsonSerialization.Services.Support;

/// <summary>Monica field naming for JSON, query parameters and conventional routes. Preserves acronym boundaries before digits and underscores.</summary>
public sealed class JsonCamelCaseNamingPolicy : JsonNamingPolicy
{
    /// <summary>The stateless policy shared by request and response projections.</summary>
    public static JsonCamelCaseNamingPolicy Instance { get; } = new();

    /// <inheritdoc />
    public override string ConvertName(string name)
    {
        if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0])) return name;

        var length = 1;
        while (length < name.Length && char.IsUpper(name[length])) length++;

        if (length > 1 && length < name.Length && name[length] is not (' ' or '_') && !char.IsDigit(name[length]))
        {
            length--;
        }

        return string.Create(name.Length, (name, length), static (buffer, state) =>
        {
            state.name.AsSpan(0, state.length).ToLowerInvariant(buffer);
            state.name.AsSpan(state.length).CopyTo(buffer[state.length..]);
        });
    }
}
