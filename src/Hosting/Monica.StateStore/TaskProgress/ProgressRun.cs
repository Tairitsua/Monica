using Microsoft.Extensions.Logging;
using Monica.StateStore.Abstractions;

namespace Monica.StateStore.TaskProgress;

/// <summary>
/// The sole writer for one execution. Pass it to workers as <see cref="IProgress{T}"/> and aggregate
/// parallel work before reporting. Await child work and finish the run before leaving the owning scope.
/// </summary>
public sealed class ProgressRun : IProgress<ProgressUpdate>, IAsyncDisposable
{
    private readonly IStateStore _store;
    private readonly string _key;
    private readonly TimeSpan _retention;
    private readonly ILogger<ProgressRun> _logger;
    private readonly DateTimeOffset _startedAt;
    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _writes = new(1, 1);
    private CancellationTokenSource? _stop;
    private Task? _pending;
    private long _published = 1;
    private long _revision = 1;
    private DateTimeOffset _updatedAt;
    private ProgressUpdate _update;
    private ProgressOutcome? _outcome;

    internal ProgressRun(ProgressSnapshot initial, IStateStore store, string key, TimeSpan retention,
        ILogger<ProgressRun> logger)
    {
        RunId = initial.RunId;
        _startedAt = _updatedAt = initial.StartedAt;
        _store = store;
        _key = key;
        _retention = retention;
        _logger = logger;
    }

    /// <summary>The ID observers pass to <see cref="ITaskProgressService.GetAsync"/>.</summary>
    public Guid RunId { get; }

    /// <summary>Captures the latest local state, which may be ahead of the store.</summary>
    public ProgressSnapshot Current
    {
        get
        {
            lock (_sync) return Snapshot();
        }
    }

    /// <summary>
    /// Replaces the local observation without storage I/O. Changes are published at most once
    /// per second automatically. Intermediate revisions can be skipped.
    /// </summary>
    public void Report(ProgressUpdate value)
    {
        lock (_sync)
        {
            EnsureRunning();
            _update = value;
            _updatedAt = DateTimeOffset.UtcNow;
            _revision++;
            _pending ??= PublishChangesAsync((_stop ??= new()).Token);
        }
    }

    /// <summary>
    /// Publishes the latest observation immediately and returns the confirmed snapshot.
    /// Use when a notification requires prior visibility. Storage failures propagate.
    /// </summary>
    public async ValueTask<ProgressSnapshot> FlushAsync(CancellationToken cancellationToken = default)
    {
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProgressSnapshot snapshot;
            lock (_sync)
            {
                EnsureRunning();
                snapshot = Snapshot();
            }

            await SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
            return snapshot;
        }
        finally
        {
            _writes.Release();
        }
    }

    /// <summary>
    /// Ends reporting, drains earlier writes and publishes the final snapshot. A supplied message
    /// replaces the last message. The outcome is final locally even if publication fails or is cancelled.
    /// Use a live publication token when confirming cancelled work.
    /// </summary>
    public async ValueTask<ProgressSnapshot> FinishAsync(ProgressOutcome outcome, string? message = null,
        CancellationToken cancellationToken = default)
    {
        Task? pending;
        ProgressSnapshot final;
        lock (_sync)
        {
            EnsureRunning();
            _outcome = outcome;
            if (message is not null) _update = _update with { Message = message };
            _updatedAt = DateTimeOffset.UtcNow;
            _revision++;
            final = Snapshot();
            pending = _pending;
        }

        _stop?.Cancel();
        if (pending is not null) await pending.ConfigureAwait(false);
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            await SaveAsync(final, cancellationToken).ConfigureAwait(false);
            return final;
        }
        finally
        {
            _writes.Release();
        }
    }

    /// <summary>
    /// Releases the writer. If the owner omitted a result, attempts to publish
    /// <see cref="ProgressOutcome.Interrupted"/> without masking the original exception.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_outcome is null)
        {
            try
            {
                await FinishAsync(ProgressOutcome.Interrupted).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Could not publish interrupted progress run {RunId}", RunId);
            }
        }

        _stop?.Dispose();
        _writes.Dispose();
    }

    private async Task PublishChangesAsync(CancellationToken stop)
    {
        while (true)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await _writes.WaitAsync().ConfigureAwait(false);
            ProgressSnapshot snapshot;
            try
            {
                lock (_sync)
                {
                    if (_outcome is not null || _published == _revision)
                    {
                        _pending = null;
                        return;
                    }

                    snapshot = Snapshot();
                }

                try
                {
                    await SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Could not publish progress run {RunId} at revision {Revision}",
                        RunId, snapshot.Revision);
                }
            }
            finally
            {
                _writes.Release();
            }

            // Check and disarm together so a report arriving during storage cannot lose its wake-up.
            lock (_sync)
            {
                if (_revision != snapshot.Revision && _outcome is null) continue;
                _pending = null;
                return;
            }
        }
    }

    private async Task SaveAsync(ProgressSnapshot snapshot, CancellationToken cancellationToken)
    {
        await _store.SaveStateAsync(_key, snapshot, cancellationToken, _retention).ConfigureAwait(false);
        _published = snapshot.Revision;
    }

    private ProgressSnapshot Snapshot() => new(RunId, _revision, _startedAt, _updatedAt, _update, _outcome);

    private void EnsureRunning()
    {
        if (_outcome is not null) throw new InvalidOperationException($"Progress run '{RunId}' has ended.");
    }
}
