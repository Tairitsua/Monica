namespace Monica.DataChannel;

/// <summary>Evidence about the target write, independent of the surrounding pipeline's final error.</summary>
public enum ChannelWriteState
{
    /// <summary>The pipeline has not attempted the target write.</summary>
    NotStarted,
    /// <summary>The target may have accepted some or all of the message. Replaying can duplicate effects.</summary>
    Indeterminate,
    /// <summary>The provider's send contract completed for every selected target. This does not imply consumption.</summary>
    Completed
}

/// <summary>One local writer call, including middleware, the target send and disposal.</summary>
/// <param name="State">Furthest confirmed write stage, even when cancellation or cleanup follows the send.</param>
/// <param name="Error">Original pipeline exception (including cancellation), or null on success.</param>
public readonly record struct ChannelWriteOutcome(ChannelWriteState State, Exception? Error);

/// <summary>Optional writer capability for callers that need to settle durable work after an error.</summary>
public interface IChannelWriterWithOutcome<in T> : IChannelWriter<T>
{
    /// <summary>Attempts one write and reports the furthest confirmed stage, including on error or cancellation.</summary>
    ValueTask<ChannelWriteOutcome> WriteWithOutcomeAsync(T message, CancellationToken cancellationToken = default);
}

/// <summary>Opt-in write evidence. No retry or remote receipt is implied.</summary>
public static class ChannelWriterExtensions
{
    /// <summary>Attempts one write. Inspect both the target state and the pipeline error before deciding on recovery.</summary>
    /// <remarks>Writers without precise evidence are treated as indeterminate once invoked if they fail.
    /// Settle durable work before propagating shutdown cancellation.</remarks>
    public static ValueTask<ChannelWriteOutcome> WriteWithOutcomeAsync<T>(this IChannelWriter<T> writer,
        T message, CancellationToken cancellationToken = default) =>
        writer is IChannelWriterWithOutcome<T> precise
            ? precise.WriteWithOutcomeAsync(message, cancellationToken)
            : WriteOnceAsync(writer, message, cancellationToken);

    private static async ValueTask<ChannelWriteOutcome> WriteOnceAsync<T>(IChannelWriter<T> writer, T message,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new(ChannelWriteState.NotStarted, new OperationCanceledException(cancellationToken));
        try
        {
            await writer.WriteAsync(message, cancellationToken);
            return new(ChannelWriteState.Completed, null);
        }
        catch (Exception error)
        {
            return new(ChannelWriteState.Indeterminate, error);
        }
    }
}
