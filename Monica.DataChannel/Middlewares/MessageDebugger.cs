using System.Text;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Middlewares;

/// <summary>Bounds a single typed capture point. Without an explicit redacted projection, only the message type is sampled.</summary>
public sealed record CaptureOptions(int MaxMessages, int MaxBytesPerMessage, Func<object?, string>? Redact = null) : IChannelMiddlewareOptions
{
    /// <inheritdoc />
    public object GetDiagnostics() => new { MaxMessages, MaxBytesPerMessage };

    /// <inheritdoc />
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBytesPerMessage);
    }
}

/// <summary>Samples a bounded, redacted projection while capture is enabled on this specific registration.</summary>
public sealed class MessageDebugger<T>(CaptureOptions options) : IChannelMiddleware<T, T>
{
    /// <inheritdoc />
    public ValueTask<T> InvokeAsync(T message, ChannelContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var store = context.GetOrCreateState(() => new MessageDebuggerMiddleware(options.MaxMessages));
        if (store.IsActive)
        {
            var text = options.Redact?.Invoke(message) ?? typeof(T).Name;
            var chars = 0;
            var bytes = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Utf8SequenceLength > options.MaxBytesPerMessage - bytes) break;
                bytes += rune.Utf8SequenceLength;
                chars += rune.Utf16SequenceLength;
            }
            store.CaptureProjection(typeof(T), context.Direction, text[..chars]);
        }
        return ValueTask.FromResult(message);
    }
}
