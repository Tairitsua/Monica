using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Monica.DataChannel.Metrics;

/// <summary>
/// Owns DataChannel message and transport output instruments.
/// </summary>
internal sealed class MessageMetrics
{
    private const string DIRECTION_TAG_NAME = "direction";
    private const string RESULT_TAG_NAME = "result";
    private const string DIRECTION_IN = "in";
    private const string DIRECTION_OUT = "out";

    private readonly Counter<long> _deliveries;
    private readonly Histogram<double> _deliveryDuration;
    private readonly Counter<long> _writes;
    private readonly Histogram<double> _writeDuration;

    /// <summary>
    /// Initializes DataChannel message instruments.
    /// </summary>
    public MessageMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(DataChannelMetricNames.MeterName);
        _deliveries = meter.CreateCounter<long>(DataChannelMetricNames.Deliveries, "{delivery}", "Pipeline deliveries.");
        _deliveryDuration = meter.CreateHistogram<double>(DataChannelMetricNames.DeliveryDuration, "s", "Pipeline delivery duration.");
        _writes = meter.CreateCounter<long>(DataChannelMetricNames.Writes, "{write}", "Endpoint write attempts.");
        _writeDuration = meter.CreateHistogram<double>(DataChannelMetricNames.WriteDuration, "s", "Endpoint write duration.");
    }

    internal void RecordDelivery(ChannelFlow source, string outcome, long started)
    {
        if (!_deliveries.Enabled && !_deliveryDuration.Enabled) return;
        var direction = new KeyValuePair<string, object?>(DIRECTION_TAG_NAME, FormatDirection(source));
        var result = new KeyValuePair<string, object?>(RESULT_TAG_NAME, outcome);
        _deliveries.Add(1, direction, result);
        _deliveryDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, direction, result);
    }

    internal void RecordWrite(ChannelFlow source, ChannelWriteState state, TimeSpan duration)
    {
        if (!_writes.Enabled && !_writeDuration.Enabled) return;
        var direction = new KeyValuePair<string, object?>(DIRECTION_TAG_NAME, FormatDirection(source));
        var result = new KeyValuePair<string, object?>(RESULT_TAG_NAME, state switch
        {
            ChannelWriteState.Completed => "completed",
            ChannelWriteState.Indeterminate => "indeterminate",
            _ => "not_started"
        });
        _writes.Add(1, direction, result);
        _writeDuration.Record(duration.TotalSeconds, direction, result);
    }

    private static string FormatDirection(ChannelFlow source)
    {
        return source switch
        {
            ChannelFlow.LocalToPeer => DIRECTION_OUT,
            ChannelFlow.PeerToLocal => DIRECTION_IN,
            _ => source.ToString().ToLowerInvariant()
        };
    }
}
