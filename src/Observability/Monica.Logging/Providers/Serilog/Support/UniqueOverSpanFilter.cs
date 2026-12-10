using Serilog.Core;
using Serilog.Events;

namespace Monica.Logging.Providers.Serilog.Support;

/// <summary>
/// Filters out duplicate rendered messages in a fixed window from their first emission.
/// </summary>
internal sealed class UniqueOverSpanFilter : ILogEventFilter
{
    private const int DEFAULT_MAX_ENTRIES = 16_384;

    private readonly Lock _sync = new();
    private readonly HashSet<string> _activeKeys = new(StringComparer.Ordinal);
    private readonly Queue<(string Key, long Timestamp)> _expirationQueue = new();
    private readonly Func<LogEvent, bool> _isEnabled;
    private readonly TimeSpan _span;
    private readonly TimeProvider _timeProvider;
    private readonly int _maxEntries;

    public UniqueOverSpanFilter(
        Func<LogEvent, bool> isEnabled,
        TimeSpan span,
        TimeProvider? timeProvider = null,
        int maxEntries = DEFAULT_MAX_ENTRIES)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(span, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _span = span;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxEntries = maxEntries;
    }

    public bool IsEnabled(LogEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        if (!_isEnabled(@event))
        {
            return true;
        }

        var key = @event.MessageTemplate.Render(@event.Properties);
        lock (_sync)
        {
            // Sample inside the lock so the FIFO queue stays in expiration order.
            var now = _timeProvider.GetTimestamp();
            while (_expirationQueue.TryPeek(out var head)
                   && _timeProvider.GetElapsedTime(head.Timestamp, now) >= _span)
            {
                _expirationQueue.Dequeue();
                _activeKeys.Remove(head.Key);
            }

            if (_activeKeys.Contains(key)) return false;
            // At capacity, let new messages through without tracking them.
            if (_activeKeys.Count >= _maxEntries) return true;

            _activeKeys.Add(key);
            _expirationQueue.Enqueue((key, now));
            return true;
        }
    }
}
