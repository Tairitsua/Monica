namespace Monica.DataChannel.Middlewares;

/// <summary>Limits the number of complete message snapshots retained at one capture point.</summary>
/// <param name="MaxMessages">Number of latest messages to keep. Defaults to 32.</param>
public sealed record CaptureOptions(int MaxMessages = 32) : IChannelMiddlewareOptions
{
    /// <inheritdoc />
    public object GetDiagnostics() => this;

    /// <inheritdoc />
    public void Validate() => ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessages);
}

/// <summary>Captures the runtime message as JSON before the next step, only while this stage is active.</summary>
/// <remarks>Operators can read the full payload. Register the debugger only on messages suitable for inspection.</remarks>
public sealed class MessageDebugger<T>(CaptureOptions options) : IChannelMiddleware<T, T>
{
    /// <inheritdoc />
    public ValueTask<T> InvokeAsync(T message, ChannelContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var store = context.GetOrCreateState(() => new MessageDebuggerMiddleware(options.MaxMessages));
        if (store.IsActive) store.Capture(message, context.Direction);
        return ValueTask.FromResult(message);
    }
}
