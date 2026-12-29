using Monica.DataChannel.Abstractions.Communication;

namespace Monica.DataChannel.Pipeline;

/// <summary>Fences a typed generation until both endpoints are ready and during two-sided shutdown.</summary>
internal sealed class ChannelGeneration : IDisposable
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _deadline = new();
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _inFlight;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(ChannelFlow, int), ChannelStageState> _stages = new();
    internal ChannelStageState? FindStage(ChannelFlow direction, int index) => _stages.GetValueOrDefault((direction, index));
    internal ChannelStageState GetStage(ChannelFlow direction, int index, ChannelPipeline pipeline) =>
        _stages.GetOrAdd((direction, index), static (_, owner) => new(owner), pipeline);

    internal Guid Id { get; } = Guid.NewGuid();
    internal CancellationToken Cancellation => _deadline.Token;
    internal bool Closing => Volatile.Read(ref _closing);
    private bool _closing;
    internal Task Ready => _ready.Task;
    internal void Open() => _ready.TrySetResult();
    internal void Enter()
    {
        lock (_gate)
        {
            if (_closing) throw new OperationCanceledException("The channel generation has closed admission.");
            _inFlight++;
        }
    }

    internal void Leave()
    {
        lock (_gate)
        {
            if (--_inFlight == 0 && _closing) _drained.TrySetResult();
        }
    }

    internal async Task DrainAsync(IEnumerable<IChannelIngress> inputs, TimeSpan timeout)
    {
        lock (_gate)
        {
            Volatile.Write(ref _closing, true);
            if (_inFlight == 0) _drained.TrySetResult();
        }
        _ready.TrySetCanceled();
        var flushes = inputs.Select(async input => await input.DrainIngressAsync(Cancellation));
        var settlement = Task.WhenAll(flushes.Append(_drained.Task));
        try
        {
            await settlement.WaitAsync(timeout);
        }
        catch (TimeoutException)
        {
            // Cancellation callbacks may fail. Join every delivery before releasing either endpoint.
            var cancellation = settlement.IsCompleted ? Task.CompletedTask : _deadline.CancelAsync();
            await ObserveAllAsync(Task.WhenAll(settlement, cancellation));
        }
        catch when (settlement.Exception is not null)
        {
            throw settlement.Exception;
        }

        static async Task ObserveAllAsync(Task work)
        {
            try { await work; }
            catch when (work.Exception is not null) { throw work.Exception; }
        }
    }

    public void Dispose() => _deadline.Dispose();
}

internal sealed class ChannelStageState(ChannelPipeline pipeline)
{
    internal ChannelPipeline Pipeline => pipeline;
    private long _filtered;
    internal long Filtered => Interlocked.Read(ref _filtered);
    internal void RecordFilter() => Interlocked.Increment(ref _filtered);
    private readonly Lock _gate = new();
    private object? _value;
    internal object? Value => Volatile.Read(ref _value);

    internal T GetOrCreate<T>(Func<T> create) where T : class
    {
        if (Value is T existing) return existing;
        lock (_gate)
        {
            if (_value is null) Volatile.Write(ref _value, create());
            return _value as T ?? throw new InvalidOperationException("A stage has one observation state per generation.");
        }
    }
}
