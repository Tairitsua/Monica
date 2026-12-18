using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monica.Application.Invocation.Services;

/// <summary>Writes exactly the declared arguments. Each parameter owns its own JSON reference scope.</summary>
/// <remarks>Envelope keys are contract parameter names. DTO naming, converters and null handling remain host-owned.</remarks>
[JsonConverter(typeof(RpcArguments.Converter))]
internal sealed record RpcArguments(MethodInfo Method, object?[] Values)
{
    internal sealed class Converter : JsonConverter<RpcArguments>
    {
        public override void Write(Utf8JsonWriter writer, RpcArguments value, JsonSerializerOptions options)
        {
            var parameters = value.Method.GetParameters();
            writer.WriteStartObject();
            for (var i = 0; i < value.Values.Length; i++)
            {
                var parameter = parameters[i];
                writer.WritePropertyName(parameter.Name!);
                JsonSerializer.Serialize(writer, value.Values[i], parameter.ParameterType, options);
            }
            writer.WriteEndObject();
        }

        public override RpcArguments Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("The RPC request writer is outbound only.");
    }
}
