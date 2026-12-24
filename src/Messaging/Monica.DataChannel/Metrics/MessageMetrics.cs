using System.Diagnostics;
using System.Diagnostics.Metrics;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Metrics;

/// <summary>
/// Owns DataChannel message and transport output instruments.
/// </summary>
public sealed class MessageMetrics
{
    private const string DIRECTION_TAG_NAME = "direction";
    private const string RESULT_TAG_NAME = "result";
    private const string DIRECTION_IN = "in";
    private const string DIRECTION_OUT = "out";
    private const string RESULT_SUCCESS = "success";
    private const string RESULT_FAILED = "failed";

    private readonly Counter<long> _messages;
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
        _messages = meter.CreateCounter<long>(
            DataChannelMetricNames.Messages,
            unit: "messages",
            description: "Messages observed by Monica DataChannel middleware.");
    }

    /// <summary>
    /// Records a successfully processed message.
    /// </summary>
    public void RecordSuccess(ChannelSide source)
    {
        RecordMessage(source, RESULT_SUCCESS);
    }

    /// <summary>
    /// Records a message that matched the middleware's error-message classification.
    /// </summary>
    public void RecordFailure(ChannelSide source)
    {
        RecordMessage(source, RESULT_FAILED);
    }

    internal void RecordDelivery(ChannelSide source, string outcome, long started)
    {
        if (!_deliveries.Enabled && !_deliveryDuration.Enabled) return;
        var direction = new KeyValuePair<string, object?>(DIRECTION_TAG_NAME, FormatDirection(source));
        var result = new KeyValuePair<string, object?>(RESULT_TAG_NAME, outcome);
        _deliveries.Add(1, direction, result);
        _deliveryDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, direction, result);
    }

    internal void RecordWrite(ChannelSide source, ChannelWriteState state, TimeSpan duration)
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

    private void RecordMessage(ChannelSide source, string result)
    {
        _messages.Add(
            1,
            new KeyValuePair<string, object?>(DIRECTION_TAG_NAME, FormatDirection(source)),
            new KeyValuePair<string, object?>(RESULT_TAG_NAME, result));
    }

    private static string FormatDirection(ChannelSide source)
    {
        return source switch
        {
            ChannelSide.Inner => DIRECTION_OUT,
            ChannelSide.Outer => DIRECTION_IN,
            _ => source.ToString().ToLowerInvariant()
        };
    }
}
