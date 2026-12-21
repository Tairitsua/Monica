using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Abstractions.Pipeline;
using Monica.DataChannel.Metrics;
using Monica.DataChannel.Models;

namespace Monica.DataChannel.Pipeline;

/// <summary>One endpoint generation. Only in-flight contexts are referenced. No I/O or callbacks under the lock.</summary>
internal sealed class ChannelOutputTracker(
    MessageMetrics? metrics, TimeProvider clock)
{
    private readonly Lock _gate = new();
    // The usual single send needs no collection. Only overlapping sends use the overflow table.
    private ChannelDataContext? _single;
    private long _admitted;
    private Dictionary<ChannelDataContext, long>? _overlap;
    private long _completed, _failed, _indeterminate, _consecutive;
    private DateTimeOffset? _attemptAt, _completedAt, _failureAt;
    private ChannelWriteState? _lastState;
    private string? _lastError;

    internal async Task DispatchAsync(IPipelineEndpoint endpoint, ChannelDataContext data)
    {
        var start = clock.GetTimestamp();
        data.PrepareWrite(clock);
        lock (_gate)
        {
            _attemptAt = clock.GetUtcNow();
            if (_single is null)
            {
                _single = data;
                _admitted = start;
            }
            else
            {
                (_overlap ??= new(ReferenceEqualityComparer.Instance)).Add(data, start);
            }
        }

        Exception? failure = null;
        try
        {
            if (endpoint is not IChannelOutput) data.BeginWrite();
            await endpoint.ReceiveDataAsync(data);
            data.CompleteWrite();
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            Finish(data, failure);
            metrics?.RecordWrite(data.Source, data.WriteState, clock.GetElapsedTime(start));
        }
    }

    private void Finish(ChannelDataContext data, Exception? failure)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_single, data)) _single = null;
            else _overlap!.Remove(data);
            _lastState = data.WriteState;
            if (data.WriteState == ChannelWriteState.Completed)
            {
                _completed++;
                _consecutive = 0;
                _completedAt = clock.GetUtcNow();
            }
            else
            {
                _failed++;
                _failureAt = clock.GetUtcNow();
                _lastError = failure?.GetType().Name;
                if (data.WriteState == ChannelWriteState.Indeterminate) _indeterminate++;
                if (data.WriteState != ChannelWriteState.NotStarted || failure is not OperationCanceledException)
                    _consecutive++;
            }
        }
    }

    internal ChannelOutputStatus Capture(bool? available)
    {
        lock (_gate)
        {
            // Compute ages only for readers. A provider changes phase without re-entering this lock.
            var active = 0;
            var oldestPending = long.MaxValue;
            var oldestWrite = long.MaxValue;
            if (_single is not null) Count(_single, _admitted);
            if (_overlap is not null)
                foreach (var (context, admitted) in _overlap) Count(context, admitted);

            void Count(ChannelDataContext context, long admitted)
            {
                var started = context.WriteStart;
                if (started == long.MinValue)
                    oldestPending = Math.Min(oldestPending, admitted);
                else
                {
                    active++;
                    oldestWrite = Math.Min(oldestWrite, started);
                }
            }

            var now = clock.GetTimestamp();
            var waiting = Age(oldestPending);
            var writing = Age(oldestWrite);
            return new ChannelOutputStatus
            {
                IsAvailable = available,
                LastAttemptAt = _attemptAt,
                LastCompletedAt = _completedAt,
                LastFailureAt = _failureAt,
                LastError = _lastError,
                LastState = _lastState,
                CompletedCount = _completed,
                FailedCount = _failed,
                IndeterminateCount = _indeterminate,
                ConsecutiveFailures = _consecutive,
                PendingWrites = (_single is null ? 0 : 1) + (_overlap?.Count ?? 0) - active,
                ActiveWrites = active,
                OldestPendingDuration = waiting,
                OldestActiveWriteDuration = writing
            };

            TimeSpan? Age(long start) => start == long.MaxValue ? null : clock.GetElapsedTime(start, now);
        }
    }

}
