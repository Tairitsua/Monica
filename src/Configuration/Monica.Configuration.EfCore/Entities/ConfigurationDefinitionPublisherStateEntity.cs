namespace Monica.Configuration.EfCore.Entities;

/// <summary>Current observation of one logical publisher for a definition.</summary>
public sealed class ConfigurationDefinitionPublisherStateEntity
{
    public string DefinitionKey { get; set; } = "";
    public string PublisherKey { get; set; } = "";
    public string? PublisherVersion { get; set; }
    public string ObservationKind { get; set; } = "";
    public string ReloadBehavior { get; set; } = "";
}
