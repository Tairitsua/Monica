using System.Globalization;

namespace Monica.Kafka.UI.UIEventBusKafka.Support;

/// <summary>Parse the submitted text without coercing invalid or incomplete values to broker defaults.</summary>
internal static class KafkaTopicValues
{
    internal static bool TryPartitions(string? text, int current, out int partitions) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out partitions) && partitions > current;

    internal static bool TryReplicationFactor(string? text, out short factor) =>
        short.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out factor) && factor > 0;

    internal static bool TryRetention(string? text, out long milliseconds) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds) && milliseconds > 0;
}
