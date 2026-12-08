namespace Monica.AI.Mcp.Internal;

/// <summary>Publishes the host's exposure once, after startup validation and before transports start.</summary>
internal sealed class McpHostExposureState
{
    private McpHostExposureSnapshot? _snapshot;
    private bool _httpEndpointsMapped;

    internal bool HttpEndpointsMapped => Volatile.Read(ref _httpEndpointsMapped);

    internal void MarkHttpEndpointsMapped() => Volatile.Write(ref _httpEndpointsMapped, true);

    internal McpHostExposureSnapshot? TryGetSnapshot() => Volatile.Read(ref _snapshot);

    internal McpHostExposureSnapshot GetRequiredSnapshot()
    {
        return TryGetSnapshot()
               ?? throw new InvalidOperationException("MCP host exposure has not been initialized by the startup lifecycle.");
    }

    internal void Publish(McpHostExposureSnapshot snapshot)
    {
        if (Interlocked.CompareExchange(ref _snapshot, snapshot, null) is not null)
        {
            throw new InvalidOperationException("MCP host exposure has already been published.");
        }
    }
}
