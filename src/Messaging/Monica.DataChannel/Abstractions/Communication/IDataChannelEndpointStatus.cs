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

/// <summary>Supplies lightweight telemetry for the directory without reading arbitrary component metadata.</summary>
public interface IDataChannelEndpointStatusSource
{
    /// <summary>Reads current in-memory transport diagnostics without I/O or activation.</summary>
    IDataChannelEndpointStatus GetStatus();
}
