namespace Monica.AI.Skills.AgentCapabilities.Models;

/// <summary>An enabled capability that can be inserted as a chat reference.</summary>
/// <param name="Kind">Catalog that owns the capability.</param>
/// <param name="Name">Stable name inside that catalog.</param>
/// <param name="Description">Short description for the reference picker.</param>
/// <param name="ToolNames">Names available for local search.</param>
public sealed record AgentCapabilityReferenceCandidate(
    AgentCapabilityKind Kind,
    string Name,
    string Description,
    IReadOnlyList<string> ToolNames);
