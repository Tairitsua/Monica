using Monica.DataChannel.Pipeline;

namespace Monica.DataChannel.Abstractions;

/// <summary>
/// Allows a component to access the pipeline that owns it.
/// Implementing components, such as middleware and endpoints, receive the pipeline reference during initialization.
/// </summary>
public interface IPipelineAware
{
    /// <summary>
    /// Gets or sets the owning pipeline instance.
    /// This reference can be used to access pipeline functionality and related components.
    /// </summary>
    public ChannelPipeline Pipe { get; set; }
}
