using Monica.DataChannel.Abstractions.Pipeline;
using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Abstractions.Communication;

public interface ICommunicationEndpoint : IPipelineEndpoint
{
    /// <summary>
    /// Initializes the communication core.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the asynchronous initialization operation.</returns>
    Task InitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops input and releases all resources, including those acquired during a failed initialization.
    /// The pipeline calls this before reinitialization and retries failed cleanup on the same instance.
    /// A successful return confirms that a replacement can start safely. Retain any resources that still
    /// need cleanup. If release cannot be verified, keep reporting the failure until the host is restarted.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    Task DisposeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the supported connection direction.
    /// </summary>
    /// <returns>The supported connection direction.</returns>
    ConnectionDirection SupportedConnectionDirection();

    /// <summary>
    /// Sends pipeline data through the communication core.
    /// </summary>
    /// <param name="data">The data context to send.</param>
    /// <returns>A task that represents the asynchronous send operation.</returns>
    Task SendDataAsync(ChannelDataContext data);
}
