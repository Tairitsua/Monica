using Confluent.Kafka;

namespace Monica.DataChannel.Providers.Kafka;

/// <summary>Detached Kafka receive metadata carried by the inbound message.</summary>
/// <remarks>Headers retain their order, duplicate names, null values, and bytes. No consumer is exposed to pipeline code.</remarks>
public sealed record KafkaMessageMetadata(
    string Topic, int Partition, long Offset, byte[]? Key, IReadOnlyList<KafkaMessageHeader> Headers, Timestamp Timestamp);

/// <summary>One raw Kafka header. Null is distinct from an empty value.</summary>
public sealed record KafkaMessageHeader(string Key, byte[]? Value);
