using Monica.Configuration.Models;

namespace Monica.Configuration.UI.Models;

/// <summary>
/// Represents a configuration node match shown in the definition search list.
/// </summary>
public sealed record ConfigurationNodeSearchMatch
{
    /// <summary>
    /// Gets the owning definition key.
    /// </summary>
    public required string DefinitionKey { get; init; }

    /// <summary>
    /// Gets the matched configuration node.
    /// </summary>
    public required ConfigurationNodeDefinition Node { get; init; }

    /// <summary>
    /// Gets the display label for the matched node.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the canonical logical path label.
    /// </summary>
    public required string PathLabel { get; init; }

    /// <summary>
    /// Gets the optional node description.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>Gets whether the description was needed to match all search terms.</summary>
    public bool MatchedInDescription { get; init; }

    /// <summary>Gets the matching excerpt of the node description.</summary>
    public string? DescriptionSnippet { get; init; }

    /// <summary>Gets whether a non-sensitive effective value was needed to match all search terms.</summary>
    public bool MatchedInValue { get; init; }

    /// <summary>Gets the matching excerpt of the non-sensitive effective value.</summary>
    public string? ValueSnippet { get; init; }
}
