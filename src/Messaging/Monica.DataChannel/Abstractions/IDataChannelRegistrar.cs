namespace Monica.DataChannel.Abstractions;

/// <summary>Accepts channel declarations only during the owning <see cref="IDataChannelSetup.Setup"/> callback.</summary>
public interface IDataChannelRegistrar
{
    /// <summary>Compiles both enabled directions before any endpoint is opened. IDs are unique within the host.</summary>
    void Add(ChannelOptions options);
}
