using Monica.Core.ApplicationRoles;

namespace Monica.DataChannel.Pipeline;

/// <summary>Fences a typed generation until both endpoints are ready and during two-sided shutdown.</summary>
internal sealed class ChannelGeneration : IDisposable
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _deadline = new();
    private readonly RoleWorkAdmission _admission = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(ChannelFlow, int), ChannelStageState> _stages = new();
    internal ChannelStageState GetStage(ChannelFlow direction, int index, ChannelPipeline pipeline) =>
        _stages.GetOrAdd((direction, index), static (_, owner) => new(owner), pipeline);

    internal Guid Id { get; } = Guid.NewGuid();
    internal CancellationToken Cancellation => _deadline.Token;
    internal bool Closing => Volatile.Read(ref _closing);
    private bool _closing;
    internal Task Ready => _ready.Task;
    internal void Open() => _ready.TrySetResult();
    internal RoleWorkAdmission.Lease Enter() => _admission.TryEnter()
        ?? throw new OperationCanceledException("The channel generation has closed admission.");

    internal Task Close(TimeSpan timeout)
    {
        Volatile.Write(ref _closing, true);
        var drained = _admission.CloseAndDrainAsync();
        _ready.TrySetCanceled();
        _deadline.CancelAfter(timeout);
        return drained;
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
