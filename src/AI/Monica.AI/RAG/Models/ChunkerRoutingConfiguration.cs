using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.Modularity.Annotations;

namespace Monica.AI.RAG.Models;

/// <summary>
/// Stores default chunker mapping for overlapping extensions.
/// </summary>
[ExcludeFromBusinessTypeDiscovery]
[Configuration("AI:ChunkerRouting", DefinitionKey = "Monica.AI.ChunkerRouting",
    DisplayName = "AI chunker routing", ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable)]
public sealed class ChunkerRoutingConfiguration
{
    /// <summary>
    /// Mapping: extension => chunker ID.
    /// </summary>
    public Dictionary<string, string> DefaultChunkers { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);
}
