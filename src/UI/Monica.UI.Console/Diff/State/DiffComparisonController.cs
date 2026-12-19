using Microsoft.Extensions.Logging;

namespace Monica.UI.Diff.State;

/// <summary>
/// Owns one reader visit. A newer draft cancels outstanding work and only the last queued
/// request is started. Ordinary edits retain accepted evidence until a new result arrives.
/// Retire the owner when changing sensitive projections or document identity.
/// </summary>
public sealed class DiffComparisonController : IAsyncDisposable
{
    private readonly Func<DiffComparisonInput, CancellationToken, Task<DiffResult>> _compare;
    private readonly ILogger _logger;
    private readonly object _sync = new();
    private DiffComparisonInput? _draft;
    private long _revision;
    private DiffComparisonEvidence? _accepted;
    private DiffComparisonFailure? _failure;
    private CancellationTokenSource? _active;
    private long _activeRevision;
    private bool _pending;
    private TaskCompletionSource? _drain;
    private bool _retired;

    /// <summary>Borrows the shared computation service and the owner's logger for this visit.</summary>
    public DiffComparisonController(IDiffHighlight service, ILogger logger)
        : this((input, token) => service.HighlightAsync(input.OriginText, input.NewText, input.Options, token), logger) { }

    internal DiffComparisonController(Func<DiffComparisonInput, CancellationToken, Task<DiffResult>> compare, ILogger logger)
    {
        _compare = compare;
        _logger = logger;
    }

    /// <summary>Returns one consistent snapshot of the current draft, evidence and work in progress.</summary>
    public DiffComparisonState State
    {
        get
        {
            lock (_sync)
                return new(_revision, _draft, _accepted, _failure, _drain is not null, _pending, _retired);
        }
    }

    /// <summary>Replaces the draft, superseding any previous request. Does not initiate comparison.</summary>
    public bool SetDraft(DiffComparisonInput input)
    {
        lock (_sync)
        {
            if (_retired || _draft == input) return false;
            _draft = input;
            Invalidate();
            return true;
        }
    }

    /// <summary>Joins a running comparison or queues the current draft. Waits for the complete serial batch.</summary>
    public Task RequestAsync()
    {
        TaskCompletionSource completion;
        lock (_sync)
        {
            if (_retired) return Task.CompletedTask;
            if (_draft is null) throw new InvalidOperationException("Set the Diff draft before requesting a comparison.");
            if (_active is null || _activeRevision != _revision) _pending = true;
            if (_drain is not null) return _drain.Task;
            completion = _drain = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _ = RunAsync(completion);
        return completion.Task;
    }

    internal void ClearEvidence()
    {
        lock (_sync)
        {
            Invalidate();
            _accepted = null;
            _failure = null;
        }
    }

    private void Invalidate()
    {
        _revision++;
        _pending = false;
        // Signal synchronously but never run callbacks inside the state lock.
        if (_active is not null) _ = _active.CancelAsync();
    }

    private async Task RunAsync(TaskCompletionSource completion)
    {
        while (true)
        {
            DiffComparisonInput input;
            CancellationTokenSource cancellation;
            lock (_sync)
            {
                if (!_pending)
                {
                    _drain = null;
                    completion.SetResult();
                    return;
                }
                _pending = false;
                input = _draft!;
                _activeRevision = _revision;
                cancellation = _active = new();
            }

            DiffResult? result = null;
            try
            {
                result = await _compare(input, cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Text comparison failed.");
            }

            lock (_sync)
            {
                if (_activeRevision == _revision)
                {
                    if (result is DiffResult.Completed compared)
                    {
                        _accepted = new(_revision, input, compared, DateTimeOffset.Now);
                        _failure = null;
                    }
                    else
                    {
                        _failure = new(_revision, input, result is DiffResult.TooLarge);
                    }
                }
                _active = null;
            }
            cancellation.Dispose();
        }
    }

    /// <summary>Cancels and drains admitted work. No retired result can replace current evidence.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _retired = true;
            Invalidate();
            _draft = null;
            _accepted = null;
            _failure = null;
            return new(_drain?.Task ?? Task.CompletedTask);
        }
    }
}
