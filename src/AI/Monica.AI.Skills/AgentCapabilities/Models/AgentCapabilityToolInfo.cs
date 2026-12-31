using System.Text.Json;
using Monica.AI.Skills.AgentCapabilities.Services;

namespace Monica.AI.Skills.AgentCapabilities.Models;

/// <summary>
/// Describes one callable tool or script surfaced by an agent capability.
/// </summary>
public sealed record AgentCapabilityToolInfo
{
    /// <summary>
    /// Captures the formatted input schema and its top-level parameters from the same source.
    /// The schema is read during construction. Pass null for a tool without a schema.
    /// </summary>
    public AgentCapabilityToolInfo(
        string name,
        string? description,
        bool isEnabled,
        JsonElement? parametersSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name.Trim();
        Description = description;
        IsEnabled = isEnabled;
        ParametersSchemaJson = AgentCapabilitySchemaParser.FormatSchema(parametersSchema);
        Parameters = AgentCapabilitySchemaParser.ParseParameters(parametersSchema);
    }

    /// <summary>
    /// Tool or script name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Optional tool description.
    /// </summary>
    public string? Description { get; }

    /// <summary>
    /// Whether this tool is available to Monica agents.
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Raw JSON schema for parameters, formatted for inspection.
    /// </summary>
    public string? ParametersSchemaJson { get; }

    /// <summary>
    /// Parsed top-level parameter rows from <see cref="ParametersSchemaJson"/>.
    /// </summary>
    public IReadOnlyList<AgentCapabilityToolParameterInfo> Parameters { get; }
}
