using System.Diagnostics.Metrics;
using Monica.Core.ObservableInstance.Models;

namespace Monica.Repository.Outbox.Metrics;

/// <summary>One physical store's local dispatch progress. Reading it never activates storage or opens a context.</summary>
internal sealed class OutboxProgress<TDbContext> : IRuntimeResourceSource
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private readonly string _registration = Guid.NewGuid().ToString("N");
    private readonly DateTime _registered;
    private readonly KeyValuePair<string, object?> _store = new("store", typeof(TDbContext).FullName);
    private readonly Counter<long>? _claimed;
    private readonly Counter<long>? _delivered;
    private readonly Counter<long>? _unconfirmed;
    private readonly UpDownCounter<long>? _active;
    private DateTime _updated;
    private DateTime? _lastAck;
    private long _completed;
    private bool _scanFailed;
    private bool _incomplete;
    private bool _aged;
    private double? _sampledAge;

    public OutboxProgress(TimeProvider time, IMeterFactory? meters = null)
    {
        _time = time;
        _registered = _updated = time.GetUtcNow().UtcDateTime;
        if (meters is null) return;
        var meter = meters.Create("Monica.Outbox");
        _claimed = meter.CreateCounter<long>("monica.outbox.claimed");
        _delivered = meter.CreateCounter<long>("monica.outbox.delivered");
        _unconfirmed = meter.CreateCounter<long>("monica.outbox.unconfirmed");
        _active = meter.CreateUpDownCounter<long>("monica.outbox.active");
        meter.CreateObservableGauge("monica.outbox.pending_head.age", ReadAge, "s");
    }

    private IEnumerable<Measurement<double>> ReadAge()
    {
        double? seconds;
        lock (_gate) seconds = _sampledAge;
        if (seconds.HasValue) yield return new Measurement<double>(seconds.Value, _store);
    }

    internal void Claimed(int count) => _claimed?.Add(count, _store);
    internal void Active(int delta) => _active?.Add(delta, _store);
    internal void Unconfirmed(int count, string result) =>
        _unconfirmed?.Add(count, _store, new KeyValuePair<string, object?>("result", result));

    internal void Acknowledged(int count)
    {
        if (count == 0) return;
        lock (_gate)
        {
            _completed += count;
            _lastAck = _updated = _time.GetUtcNow().UtcDateTime;
        }
        _delivered?.Add(count, _store);
    }

    internal void PassCompleted(int claimed, int delivered, bool scanFailed = false)
    {
        lock (_gate)
        {
            if (claimed > 0 || _scanFailed != scanFailed) _updated = _time.GetUtcNow().UtcDateTime;
            _scanFailed = scanFailed;
            if (claimed > 0) _incomplete = delivered < claimed;
        }
    }

    internal void Sample(TimeSpan? age, TimeSpan interval)
    {
        lock (_gate)
        {
            _sampledAge = Math.Max(0, age.GetValueOrDefault().TotalSeconds);
            _aged = age > interval;
            if (age is null) _incomplete = false;
            _updated = _time.GetUtcNow().UtcDateTime;
        }
    }

    public IEnumerable<RuntimeResource> GetResources()
    {
        lock (_gate)
        {
            var reason = _scanFailed ? "Outbox scan failed."
                : _aged ? "Pending outbox head exceeds the maintenance interval."
                : _incomplete ? "Some claimed messages were not acknowledged." : null;
            var health = reason is not null ? RuntimeResourceHealth.Degraded
                : _lastAck.HasValue ? RuntimeResourceHealth.Healthy : RuntimeResourceHealth.Unknown;
            var context = typeof(TDbContext);
            return [new RuntimeResource($"Outbox:{context.FullName}", _registration, context.Name, context,
                "Outbox", null, health.ToString(), health, _registered, _updated, reason,
                LastProgressAt: _lastAck, Completed: _completed) { Kind = "Outbox" }];
        }
    }
}
