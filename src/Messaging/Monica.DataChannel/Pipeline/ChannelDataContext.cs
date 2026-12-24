using System.Dynamic;

namespace Monica.DataChannel.Pipeline;

/// <summary>
/// Represents the data context that flows through a pipeline.
/// Wraps the payload together with its metadata during transport and processing.
/// Serves as the primary transfer unit inside the data pipeline.
/// </summary>
public class ChannelDataContext
{
    /// <summary>
    /// Initializes a new instance of <see cref="ChannelDataContext"/>.
    /// </summary>
    /// <param name="source">The origin side of the data.</param>
    /// <param name="data">The payload.</param>
    public ChannelDataContext(ChannelSide source, object? data)
    {
        Source = source;
        Data = data;
    }
    
    /// <summary>
    /// Gets or sets the side from which the data entered the pipeline.
    /// The value is either <see cref="ChannelSide.Inner"/> or <see cref="ChannelSide.Outer"/>.
    /// </summary>
    public ChannelSide Source { get; set; }

    /// <summary>
    /// Gets or sets the metadata bag.
    /// Stores additional contextual information that endpoints or middleware can inspect and use.
    /// </summary>
    public ExpandoObject Metadata { get => field ??= new(); set; }

    /// <summary>Stable reason when a typed inbound filter intentionally completed the delivery.</summary>
    public string? FilterReason { get; internal set; }

    /// <summary>
    /// Gets or sets the payload.
    /// Represents the actual data being transported.
    /// </summary>
    public object? Data { get; set; }

    /// <summary>Gets or sets cancellation for this delivery. Receivers should pass it to asynchronous work.</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>
    /// Gets the CLR type of the current payload.
    /// </summary>
    public Type? DataType => Data?.GetType();

    // Set only on typed failure. The pipeline logs once after cleanup and preserves the original exception.
    internal int FailureStage { get; set; } = -1;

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

    // TODO: Handle error payloads.

    /// <summary>
    /// Copies metadata from another data context into the current instance.
    /// </summary>
    /// <param name="data">The source data context.</param>
    /// <returns>The current data context instance.</returns>
    public ChannelDataContext CopyMetadata(ChannelDataContext data)
    {
        IDictionary<string, object?> destination = Metadata;
        foreach (var (key, value) in (IDictionary<string, object?>)data.Metadata) destination[key] = value;
        return this;
    }
}

/// <summary>
/// Identifies the side where the data originated and therefore the direction it travels in the channel.
/// Data originating from the inner endpoint is delivered to the outer endpoint, and vice versa.
/// </summary>
public enum ChannelSide
{
    /// <summary>
    /// The data originated from the inner endpoint.
    /// </summary>
    Inner,

    /// <summary>
    /// The data originated from the outer endpoint.
    /// </summary>
    Outer
}
