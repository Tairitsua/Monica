namespace Monica.DataChannel.Abstractions.Communication;

/// <summary>Stops admitting source records and settles their acknowledgements while the endpoint can still send.</summary>
public interface IChannelIngress
{
    /// <summary>Drains accepted input. Deadline cancellation ends graceful acknowledgement.</summary>
    Task DrainIngressAsync(CancellationToken deadline);
}
