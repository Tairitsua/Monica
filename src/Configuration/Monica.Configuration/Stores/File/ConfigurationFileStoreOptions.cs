namespace Monica.Configuration.Stores.File;

/// <summary>Options for the file-backed configuration store.</summary>
public sealed class ConfigurationFileStoreOptions
{
    /// <summary>Directory containing the atomic store.json state and metadata-only writer lock.</summary>
    public string RootDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "monica-configuration");
}
