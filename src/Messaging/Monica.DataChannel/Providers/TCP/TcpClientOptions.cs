using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Providers.TCP.Utils;

namespace Monica.DataChannel.Providers.TCP
{
    /// <summary>
    /// Configures an outbound TCP endpoint for a data-channel pipeline.
    /// </summary>
    public class TcpClientOptions : FramedTransportOptions<TcpClientEndpoint, TcpChunk, TcpWrite>
    {
        /// <summary>
        /// Gets or sets the connection name and resolved TCP address.
        /// </summary>
        public KeyValuePair<string, ConnectedExtend> ClientAddress { get; set; }

        /// <summary>
        /// Gets or sets whether the TCP client worker should run.
        /// </summary>
        public bool IsClient { get; set; }

        /// <summary>Maximum time per connection to acquire the send lock and write one frame.
        /// Defaults to 30 seconds. An earlier caller cancellation wins. A timed-out write
        /// retires the socket only if transport I/O started. No automatic replay occurs.</summary>
        public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Initializes TCP client options with the supported data direction.
        /// </summary>
        /// <param name="direction">The data direction exposed by the endpoint.</param>
        public TcpClientOptions(ConnectionDirection direction = ConnectionDirection.InputAndOutput)
        {
            Type = CommunicationType.TCP;
            Direction = direction;
        }

        /// <inheritdoc />
        protected override CommunicationOptions CopyForChannel()
        {
            var copy = (TcpClientOptions)base.CopyForChannel();
            if (ClientAddress.Value is { } address)
                copy.ClientAddress = new(ClientAddress.Key, new ConnectedExtend { Address = address.Address, IsMainConnected = address.IsMainConnected });
            return copy;
        }

        /// <inheritdoc />
        public override void EnrichOrValidate()
        {
            if (WriteTimeout.TotalMilliseconds is < 1 or > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(WriteTimeout));
            ArgumentException.ThrowIfNullOrWhiteSpace(ClientAddress.Key);
            if (ClientAddress.Value?.Address is not { } address || string.IsNullOrWhiteSpace(address.Item1))
                throw new ArgumentException("TCP client host is required.", nameof(ClientAddress));
            if (address.Item2 is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(ClientAddress));
            if (Direction is not (ConnectionDirection.Input or ConnectionDirection.Output or ConnectionDirection.InputAndOutput))
                throw new ArgumentOutOfRangeException(nameof(Direction));
        }
    }
}
