using Monica.Core.ObservableInstance.Models;

namespace Monica.DataChannel.Models;

/// <summary>Accepted attempts in one direction since this registration was created. Times are UTC.
/// Completion includes receiver and scope cleanup and says nothing about application-level parsing or broker confirmation.</summary>
public sealed record ChannelDeliveryProgress(ChannelFlow Direction, long Received, DateTime? LastReceivedAt,
    long Completed, DateTime? LastCompletedAt, long Failed, long Filtered, long Cancelled)
{
    internal RuntimeDeliveryProgress ToRuntime() =>
        new(Received, LastReceivedAt, Completed, LastCompletedAt, Failed, Filtered, Cancelled);
}
