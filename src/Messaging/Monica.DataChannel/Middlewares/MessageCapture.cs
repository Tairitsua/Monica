using Monica.DataChannel.Models;

namespace Monica.DataChannel.Middlewares;

/// <summary>Bounded, initially paused capture for a single debugger stage and channel generation.</summary>
public sealed class MessageCapture
{
    private readonly Queue<DebugMessageSnapshot> _messages = new();
    private readonly Lock _gate = new();
    private long _sequence;

    internal MessageCapture(int capacity) => MaxQueueSize = capacity;

    /// <summary>Capacity specified by the stage's capture options.</summary>
    public int MaxQueueSize { get; }

    /// <summary>Enables payload capture until paused or the generation ends.</summary>
    public bool IsActive { get => Volatile.Read(ref field); set => Volatile.Write(ref field, value); }

    /// <summary>Returns detached snapshots, oldest first.</summary>
    public IReadOnlyList<DebugMessageSnapshot> GetDebugMessageSnapshots()
    {
        lock (_gate) return _messages.ToArray();
    }

    /// <summary>Clears retained samples without changing capture state.</summary>
    public void ClearDebugMessages()
    {
        lock (_gate) _messages.Clear();
    }

    internal void Capture(object? message, ChannelFlow direction)
    {
        var payload = DataChannelValueSnapshot.CaptureMessage(message);
        lock (_gate)
        {
            if (!IsActive) return;
            if (_messages.Count == MaxQueueSize) _messages.Dequeue();
            _messages.Enqueue(new(++_sequence, DateTime.UtcNow, direction, payload.Json ?? payload.CaptureError!,
                payload.TypeName ?? "null", payload));
        }
    }
}
