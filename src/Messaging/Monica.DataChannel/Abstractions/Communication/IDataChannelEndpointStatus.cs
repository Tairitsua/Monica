using Monica.DataChannel.Models;

namespace Monica.DataChannel.Abstractions.Communication;

/// <summary>Supplies direction and detached provider diagnostics while capturing an endpoint snapshot.</summary>
public interface IDataChannelEndpointStatus
{
    /// <summary>Configured endpoint direction.</summary>
    ConnectionDirection Direction { get; }
    /// <summary>Optional detached routing identity for operator navigation.</summary>
    EndpointTransportInfo? Transport => null;
    /// <summary>Optional immutable delivery diagnostics captured by a partitioned input.</summary>
    PartitionedInputStatus? InputStatus { get; }
}
