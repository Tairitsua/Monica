namespace Monica.DataChannel.Models;

/// <summary>Identifies the actual registration stage of a captured pipeline component.</summary>
public enum PipelineComponentStage
{
    /// <summary>The declared local endpoint.</summary>
    LocalEndpoint,
    /// <summary>The declared peer endpoint.</summary>
    PeerEndpoint,
    /// <summary>One step in a directional middleware chain.</summary>
    Transform
}
