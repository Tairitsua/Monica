namespace Monica.DataChannel.Models;

/// <summary>Detached payload captured at one directional step, with a sequence preserved across queue clears.</summary>
public sealed record DebugMessageSnapshot(long Sequence, DateTime Timestamp, ChannelFlow Direction,
    string FormattedContent, string MessageType, DataChannelValueSnapshot Payload);
