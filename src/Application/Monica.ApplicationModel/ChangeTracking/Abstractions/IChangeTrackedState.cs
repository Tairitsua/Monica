using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Monica.ApplicationModel.ChangeTracking.Abstractions;

/// <summary>
/// Captures a state baseline for change-chain replay without a persistence dependency.
/// </summary>
public interface IChangeTrackedState
{
    /// <summary>
    /// Extracts the current state into a serialized change-chain baseline.
    /// The default uses the compact change-chain baseline JSON policy.
    /// </summary>
    public string GetCurTracingData()
    {
        return JsonSerializer.Serialize((object)this, ChangeTrackingJsonPolicy.TracingDataOptions);
    }
}

internal static class ChangeTrackingJsonPolicy
{
    internal static JsonSerializerOptions TracingDataOptions { get; } = CreateTracingDataOptions();

    private static JsonSerializerOptions CreateTracingDataOptions()
    {
        var options = new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
            TypeInfoResolver = new IgnorePropertyContractResolver()
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    // https://devblogs.microsoft.com/dotnet/system-text-json-in-dotnet-7/#example-conditional-serialization
    private sealed class IgnorePropertyContractResolver : DefaultJsonTypeInfoResolver
    {
        public override JsonTypeInfo GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            var typeInfo = base.GetTypeInfo(type, options);

            if (typeInfo.Kind != JsonTypeInfoKind.Object)
            {
                return typeInfo;
            }

            foreach (var property in typeInfo.Properties)
            {
                if (property.PropertyType == typeof(string))
                {
                    property.ShouldSerialize = (_, value) => !string.IsNullOrEmpty((string?)value);
                }
                // These infrastructure properties are not part of a change-chain baseline.
                else if (property.Name is "Id" or "ExtraProperties")
                {
                    property.ShouldSerialize = (_, _) => false;
                }
            }

            return typeInfo;
        }
    }
}
