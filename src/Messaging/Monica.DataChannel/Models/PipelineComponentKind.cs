namespace Monica.DataChannel.Models;

/// <summary>
/// Enum describing pipeline component roles for the UI.
/// </summary>
public enum PipelineComponentKind
{
    /// <summary>
    /// Represents a pipeline endpoint component.
    /// </summary>
    Endpoint,
    
    /// <summary>
    /// Represents a transformation middleware.
    /// </summary>
    TransformMiddleware
}
