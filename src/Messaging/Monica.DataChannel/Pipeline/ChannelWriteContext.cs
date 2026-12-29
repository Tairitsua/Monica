namespace Monica.DataChannel.Pipeline;

/// <summary>Tracks cancellation and write evidence for one delivery. The provider receives the typed payload separately.</summary>
public sealed class ChannelWriteContext
{
    internal ChannelWriteContext(ChannelFlow direction, CancellationToken token)
    {
        Direction = direction;
        CancellationToken = token;
    }

    /// <summary>Linked caller and drain deadline for this delivery.</summary>
    public CancellationToken CancellationToken { get; internal set; }
    internal ChannelFlow Direction { get; }
    internal int FailureStage { get; set; } = -1;
    internal FilterResult Filter { get; set; }

    internal ChannelWriteState WriteState { get; private set; }
    private TimeProvider? _writeClock;
    private long _writeStart;
    internal long WriteStart => Volatile.Read(ref _writeStart);

    internal void PrepareWrite(TimeProvider clock)
    {
        _writeClock = clock;
        _writeStart = long.MinValue;
        WriteState = ChannelWriteState.NotStarted;
    }

    /// <summary>Checks cancellation and marks the first possible transport side effect.</summary>
    /// <remarks>Call before each target. A later target cannot erase evidence from an earlier send.</remarks>
    public void BeginWrite()
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (WriteState != ChannelWriteState.NotStarted) return;
        WriteState = ChannelWriteState.Indeterminate;
        if (_writeClock is not null) Volatile.Write(ref _writeStart, _writeClock.GetTimestamp());
    }

    /// <summary>Records the provider's completion before any later cancellation check or cleanup.</summary>
    public void CompleteWrite() => WriteState = ChannelWriteState.Completed;
}
