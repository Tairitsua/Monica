namespace Monica.DataChannel.Abstractions.Communication;

/// <summary>
/// Supported connection directions.
/// </summary>
public enum ConnectionDirection
{
    None,
    /// <summary>
    /// Can receive data.
    /// </summary>
    Input,
    /// <summary>
    /// Can send data.
    /// </summary>
    Output,
    /// <summary>
    /// Supports bidirectional communication.
    /// </summary>
    InputAndOutput
}
