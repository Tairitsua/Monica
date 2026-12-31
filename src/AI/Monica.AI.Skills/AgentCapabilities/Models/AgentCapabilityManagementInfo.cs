using Monica.Core.Configuration;

namespace Monica.AI.Skills.AgentCapabilities.Models;

/// <summary>
/// Complete management view for skill and MCP capability catalogs.
/// </summary>
public sealed record AgentCapabilityManagementInfo(
    bool AreSkillsEnabled,
    bool AreMcpToolsEnabled,
    long Revision,
    IReadOnlyList<AgentCapabilityEntryInfo> Skills,
    IReadOnlyList<AgentCapabilityEntryInfo> McpEntries,
    IReadOnlyList<AgentCapabilityFileSkillSourceStatusInfo> FileSkillSources)
{
    /// <summary>Published local tools selected by UseTools. Excluded candidates and MCP tools are omitted.</summary>
    public IReadOnlyList<AssistantToolInfo> NativeTools { get; init; } = [];

    /// <summary>Observed settings revisions. Null for read-only catalogs.</summary>
    public OptionsRevision? CapabilityRevision { get; init; }

    /// <summary>Revision used when editing external clients. Independent from capability switches.</summary>
    public OptionsRevision? ProfileRevision { get; init; }

    /// <summary>
    /// All entries in display order.
    /// </summary>
    public IReadOnlyList<AgentCapabilityEntryInfo> Entries => [..Skills, ..McpEntries];

    internal AgentCapabilityManagementInfo Project(bool viewSkills, bool manageSkills, bool viewMcp, bool manageMcp) =>
        viewSkills && manageSkills && viewMcp && manageMcp ? this : this with
        {
            CapabilityRevision = manageSkills || manageMcp ? CapabilityRevision : null,
            ProfileRevision = manageMcp ? ProfileRevision : null,
            AreSkillsEnabled = viewSkills && AreSkillsEnabled,
            AreMcpToolsEnabled = viewMcp && AreMcpToolsEnabled,
            FileSkillSources = manageSkills ? FileSkillSources : [],
            NativeTools = viewSkills ? NativeTools : [],
            Skills = Visible(Skills, viewSkills, manageSkills),
            McpEntries = Visible(McpEntries, viewMcp, manageMcp)
        };

    private static IReadOnlyList<AgentCapabilityEntryInfo> Visible(
        IReadOnlyList<AgentCapabilityEntryInfo> entries, bool view, bool manage) =>
        !view ? [] : manage ? entries : entries.Select(entry => entry.WithoutSensitiveDetails()).ToArray();
}

/// <summary>A tool selected for the assistant at startup and its availability under the current skill switches.</summary>
/// <param name="Id">Stable catalog identity across changes to the public tool name.</param>
/// <param name="Name">Name presented to the model.</param>
/// <param name="Skill">Owning class skill, or null for a directly selected operation or framework service.</param>
/// <param name="Description">Description visible to the model, when supplied.</param>
/// <param name="IsEnabled">Current switch state. Caller permissions are checked separately at invocation.</param>
/// <param name="InputSchema">Published input contract, when available.</param>
/// <param name="OutputSchema">Published result contract, when available.</param>
public sealed record AssistantToolInfo(string Id, string Name, string? Skill, string? Description,
    bool IsEnabled, System.Text.Json.JsonElement? InputSchema, System.Text.Json.JsonElement? OutputSchema);
