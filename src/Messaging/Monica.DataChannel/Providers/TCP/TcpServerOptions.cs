using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.DataChannel.Providers.TCP
{
    /// <summary>
    /// Configures a TCP listener endpoint for a data-channel pipeline.
    /// </summary>
    /// <remarks>Each accepted peer delivers input independently and owns a separate decoder.
    /// The application decides how to handle duplicate feeds.</remarks>
    public class TcpServerOptions : FramedTransportOptions<TcpServerEndpoint, TcpChunk, TcpWrite>
    {
        /// <summary>
        /// Gets or sets the listener name and resolved TCP address.
        /// </summary>
        public KeyValuePair<string, ConnectedExtend> ServerAddress { get; set; }

        /// <summary>
        /// Gets or sets whether the TCP listener worker should run.
        /// </summary>
        public bool IsServer {  get; set; }
        /// <summary>
        /// Gets or sets the interval for sending heartbeats when no data is flowing.
        /// </summary>
        public TimeSpan? SendTime { get; set; }

        /// <summary>Maximum time per connection to acquire the send lock and write one frame.
        /// Defaults to 30 seconds. An earlier caller cancellation wins. A timed-out write
        /// retires the socket only if transport I/O started. No automatic replay occurs.</summary>
        public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Initializes TCP server options with the supported data direction.
        /// </summary>
        /// <param name="direction">The data direction exposed by the endpoint.</param>
        public TcpServerOptions(ConnectionDirection direction = ConnectionDirection.InputAndOutput)
        {
            Type = CommunicationType.TCP;
            Direction = direction;
        }

        /// <inheritdoc />
        protected override CommunicationOptions CopyForChannel()
        {
            var copy = (TcpServerOptions)base.CopyForChannel();
            if (ServerAddress.Value is { } address)
                copy.ServerAddress = new(ServerAddress.Key, new ConnectedExtend { Address = address.Address, IsMainConnected = address.IsMainConnected });
            return copy;
        }

        /// <inheritdoc />
        public override void EnrichOrValidate()
        {
            if (WriteTimeout.TotalMilliseconds is < 1 or > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(WriteTimeout));
            ArgumentException.ThrowIfNullOrWhiteSpace(ServerAddress.Key);
            if (ServerAddress.Value?.Address is not { } address || !System.Net.IPAddress.TryParse(address.Item1, out _))
                throw new ArgumentException("TCP server bind address must be an IP address.", nameof(ServerAddress));
            if (address.Item2 is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(ServerAddress));
            if (SendTime is { } interval && interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(SendTime));
            if (Direction is not (ConnectionDirection.Input or ConnectionDirection.Output or ConnectionDirection.InputAndOutput))
                throw new ArgumentOutOfRangeException(nameof(Direction));
        }
    }


}
