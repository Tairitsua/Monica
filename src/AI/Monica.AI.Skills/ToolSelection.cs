using Monica.ApplicationModel.Models;
using Monica.Core.Authorization.Models;
using Monica.Core.Skills;

namespace Monica.AI.Skills;

/// <summary>
/// Selects tools for one consumer. Includes form a union. Exclusions always win.
/// Selectors run once during host composition and must not depend on a request.
/// </summary>
public sealed class ToolSelection
{
    internal List<(string Client, Func<ApplicationOperationDefinition, bool> Match)> Operations { get; } = [];
    internal List<Func<ApplicationOperationDefinition, bool>> Application { get; } = [];
    internal List<Func<PermissionDefinition, bool>> Framework { get; } = [];
    internal List<Func<Skill, bool>> Skills { get; } = [];
    internal HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal PermissionTraits ExcludedTraits { get; private set; }

    /// <summary>
    /// Includes ordinary public JSON operations. Configure the named HttpClient with the application
    /// base address and appropriate downstream credentials. Never forward a gateway token by default.
    /// </summary>
    public void IncludePublicOperations(string clientName, Func<ApplicationOperationDefinition, bool>? where = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
        Operations.Add((clientName, where ?? (_ => true)));
    }

    /// <summary>
    /// Includes generated application contracts through AddApplicationInvocation. The application owns
    /// routing, local caller identity and remote authorization. Includes non-HTTP contracts by default.
    /// Do not select the same operation through both this and a named HTTP client.
    /// </summary>
    public void IncludeApplicationOperations(Func<ApplicationOperationDefinition, bool>? where = null) =>
        Application.Add(where ?? (_ => true));

    /// <summary>Includes explicitly annotated services by their registered permission metadata.</summary>
    public void IncludeFrameworkTools(Func<PermissionDefinition, bool>? where = null) =>
        Framework.Add(where ?? (_ => true));

    /// <summary>Includes one permission group from the registered framework tools.</summary>
    public void IncludeFrameworkTools(string group) =>
        IncludeFrameworkTools(permission => string.Equals(permission.Group, group, StringComparison.OrdinalIgnoreCase));

    /// <summary>Includes enabled runtime class skills, including instruction-only skills.</summary>
    public void IncludeSkills() => Skills.Add(_ => true);

    /// <summary>Includes one discovered class skill and its tools when available.</summary>
    public void IncludeSkill<T>() where T : Skill => Skills.Add(skill => skill is T);

    /// <summary>Excludes a stable tool ID. A tool name can also be used for an explicit exclusion.</summary>
    public void Exclude(string id) => Excluded.Add(id);

    /// <summary>Excludes tools with any matching declared permission trait. Unclassified operations are unaffected.</summary>
    public void Exclude(PermissionTraits traits) => ExcludedTraits |= traits;
}
