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
            Skills = Visible(Skills, viewSkills, manageSkills),
            McpEntries = Visible(McpEntries, viewMcp, manageMcp)
        };

    private static IReadOnlyList<AgentCapabilityEntryInfo> Visible(
        IReadOnlyList<AgentCapabilityEntryInfo> entries, bool view, bool manage) =>
        !view ? [] : manage ? entries : entries.Select(entry => entry.WithoutSensitiveDetails()).ToArray();
}
