namespace Monica.DataChannel.Providers.Kafka;

/// <summary>A borrowed Kafka value and its delivery metadata. A null value denotes a tombstone.</summary>
public sealed record KafkaInboundMessage(ReadOnlyMemory<byte>? Value, KafkaMessageMetadata Metadata);

/// <summary>A Kafka publication with explicit key, raw value and ordered headers. Null and empty byte sequences are distinct.</summary>
public sealed record KafkaOutboundMessage(ReadOnlyMemory<byte>? Value, ReadOnlyMemory<byte>? Key = null,
    IReadOnlyList<KafkaMessageHeader>? Headers = null);
