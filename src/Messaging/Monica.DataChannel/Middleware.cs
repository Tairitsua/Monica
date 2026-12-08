namespace Monica.DataChannel;

/// <summary>Identity of a delivery and its current zero-based stage. Source buffers are borrowed until completion.</summary>
public readonly record struct ChannelContext(string ChannelId, ChannelFlow Direction, int StageIndex, Guid Generation)
{
    internal Pipeline.ChannelStageState? Stage { get; init; }

    /// <summary>Gets generation-local observation state for this registration. The factory must create thread-safe
    /// state without capturing scoped services, delivery buffers or resources that need disposal.</summary>
    public T GetOrCreateState<T>(Func<T> create) where T : class =>
        (Stage ?? throw new InvalidOperationException("This context is detached from a channel.")).GetOrCreate(create);

    /// <summary>Records an application observation that should appear in channel history without failing delivery.</summary>
    public void RecordException(Exception error, string description) => Stage?.Pipeline.CollectException(error, this, description);
}

/// <summary>Transforms one message and passes its result to the next step.</summary>
public interface IChannelMiddleware<in TIn, TOut>
{
    /// <summary>Processes a single delivery attempt in its shared dependency injection scope.</summary>
    ValueTask<TOut> InvokeAsync(TIn message, ChannelContext context, CancellationToken cancellationToken);
}

/// <summary>Handles a completed inbound chain.</summary>
public interface IChannelReceiver<in T>
{
    /// <summary>Completes after all work for this attempt has finished.</summary>
    ValueTask ReceiveAsync(T message, ChannelContext context, CancellationToken cancellationToken);
}

/// <summary>Registration-local immutable configuration. Validation must be deterministic and free of I/O.</summary>
public interface IChannelMiddlewareOptions
{
    /// <summary>Throws an argument exception for invalid values.</summary>
    void Validate() { }
    /// <summary>Returns an explicitly safe projection for operator diagnostics. The default only identifies the options type.</summary>
    object? GetDiagnostics() => null;
}

/// <summary>One scoped step in a declared direction. Each occurrence has independent local options.</summary>
public sealed class Middleware
{
    private Middleware(Type type, IChannelMiddlewareOptions? options) => (StepType, Options) = (type, options);
    /// <summary>Concrete step to activate once per attempt.</summary>
    public Type StepType { get; }
    /// <summary>Options passed directly to this step's constructor.</summary>
    public IChannelMiddlewareOptions? Options { get; }
    /// <summary>Declares a transform or inbound filter. All other constructor dependencies come from the attempt scope.</summary>
    public static Middleware Use<TStep>(IChannelMiddlewareOptions? options = null) where TStep : class =>
        new(typeof(TStep), options);
}

/// <summary>Conditionally ends a ToLocal delivery while preserving the type of messages that continue.</summary>
public interface IChannelFilter<in T>
{
    /// <summary>Returns a deliberate disposition. Exceptions and cancellation propagate as failures.</summary>
    ValueTask<FilterResult> EvaluateAsync(T message, ChannelContext context, CancellationToken cancellationToken);
}

/// <summary>Result of an inbound filter. Reason codes must come from the rule's finite vocabulary.</summary>
public readonly record struct FilterResult
{
    private FilterResult(string reason) => ReasonCode = reason;
    /// <summary>Null when the message should continue.</summary>
    public string? ReasonCode { get; }
    /// <summary>Continue with the original message.</summary>
    public static FilterResult Continue => default;
    /// <summary>Finish successfully without dispatching the message. Use a stable code, up to 64 characters.</summary>
    public static FilterResult Filtered(string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reasonCode.Length, 64);
        return new(reasonCode);
    }
}
