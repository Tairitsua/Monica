namespace Monica.DataChannel.Metrics;

/// <summary>
/// Defines meter and instrument names emitted by the DataChannel module.
/// </summary>
public static class DataChannelMetricNames
{
    /// <summary>
    /// Meter name used for DataChannel metrics.
    /// </summary>
    public const string MeterName = "Monica.DataChannel";

    /// <summary>
    /// Counter instrument that records messages observed by DataChannel middleware.
    /// </summary>
    public const string Messages = "monica.datachannel.messages";

    /// <summary>Accepted pipeline deliveries by direction and outcome.</summary>
    public const string Deliveries = "monica.datachannel.deliveries";

    /// <summary>Elapsed pipeline delivery time including cleanup, in seconds.</summary>
    public const string DeliveryDuration = "monica.datachannel.delivery.duration";

    /// <summary>Endpoint attempts by direction and write state.</summary>
    public const string Writes = "monica.datachannel.writes";

    /// <summary>Elapsed endpoint dispatch time, including transport queueing, in seconds.</summary>
    public const string WriteDuration = "monica.datachannel.write.duration";
}
