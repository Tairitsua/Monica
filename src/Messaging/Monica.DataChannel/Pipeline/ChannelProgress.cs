using Monica.DataChannel.Models;

namespace Monica.DataChannel.Pipeline;

/// <summary>Per-direction counters. Concurrent deliveries can be in progress while a snapshot is read.</summary>
internal sealed class ChannelProgress(ChannelFlow direction)
{
    private long _received, _lastReceived, _completed, _lastCompleted, _failed, _filtered, _cancelled;

    internal void Receive()
    {
        Interlocked.Increment(ref _received);
        Advance(ref _lastReceived);
    }

    internal void Complete()
    {
        Interlocked.Increment(ref _completed);
        Advance(ref _lastCompleted);
    }

    internal void Fail() => Interlocked.Increment(ref _failed);
    internal void Cancel() => Interlocked.Increment(ref _cancelled);
    internal void Filter() => Interlocked.Increment(ref _filtered);

    private static void Advance(ref long ticks)
    {
        var now = DateTime.UtcNow.Ticks;
        long previous;
        do
        {
            previous = Volatile.Read(ref ticks);
            if (previous >= now) return;
        } while (Interlocked.CompareExchange(ref ticks, now, previous) != previous);
    }

    private static DateTime? ReadTime(ref long ticks)
    {
        var value = Volatile.Read(ref ticks);
        return value == 0 ? null : new DateTime(value, DateTimeKind.Utc);
    }

    internal ChannelDeliveryProgress Capture() => new(direction, Volatile.Read(ref _received), ReadTime(ref _lastReceived),
        Volatile.Read(ref _completed), ReadTime(ref _lastCompleted), Volatile.Read(ref _failed),
        Volatile.Read(ref _filtered), Volatile.Read(ref _cancelled));
}
