using Monica.AI.Configuration.Services;
using Monica.Core.Configuration;
using Monica.Core.Authorization;
using Monica.Modules;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.Core.Results;

namespace Monica.AI.Facades;

/// <summary>
/// UI-facing entry point for inspecting and toggling independently registered agent capabilities.
/// </summary>
public sealed class AgentCapabilityFacade(
    IPermissionAuthorizer authorizer,
    IPermissionCatalog permissions,
    IAgentCapabilityService capabilityService)
{
    /// <summary>
    /// Gets the current management view for all registered capability sources using cached discovery.
    /// </summary>
    public async Task<Result<AgentCapabilityManagementInfo>> GetManagementInfoAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AgentCapabilityManagementInfo>();

        var manage = (await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct)).IsAllowed;
        return await ReadAsync(capabilityService.GetManagementInfoAsync, manage, ct);
    }

    /// <summary>
    /// Explicitly invalidates discovery caches and rebuilds the management view without writing enablement state.
    /// </summary>
    public async Task<Result<AgentCapabilityManagementInfo>> RefreshAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AgentCapabilityManagementInfo>();

        return await ReadAsync(capabilityService.RefreshAsync, true, ct);
    }

    private async Task<bool> CanViewMcpAsync(CancellationToken ct) =>
        permissions.TryGet(McpPermissions.View, out _) && (await authorizer.AuthorizeAsync(McpPermissions.View, ct: ct)).IsAllowed;

    private async Task<Result<AgentCapabilityManagementInfo>> ReadAsync(
        Func<CancellationToken, Task<AgentCapabilityManagementInfo>> load, bool manageSkills, CancellationToken ct)
    {
        var viewMcp = await CanViewMcpAsync(ct);
        var manageMcp = viewMcp && (await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct)).IsAllowed;
        return await ExecuteAsync(async () => (await load(ct)).Project(true, manageSkills, viewMcp, manageMcp));
    }

    /// <summary>
    /// Gets reference-completion candidates from enabled and disabled capabilities.
    /// </summary>
    public async Task<Result<IReadOnlyList<AgentCapabilityReferenceCandidate>>> GetReferenceCandidatesAsync(
        string? query = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<AgentCapabilityReferenceCandidate>>();

        var viewMcp = await CanViewMcpAsync(ct);
        return await ExecuteAsync<IReadOnlyList<AgentCapabilityReferenceCandidate>>(async () =>
            (await capabilityService.GetReferenceCandidatesAsync(query, ct))
                .Where(candidate => candidate.Kind != AgentCapabilityKind.Mcp || viewMcp).ToArray());
    }

    /// <summary>
    /// Persists the global runtime switch for a capability catalog; does not rebuild management or invalidate discovery.
    /// </summary>
    public async Task<Result> SetCatalogEnabledAsync(
        AgentCapabilityKind kind,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(kind == AgentCapabilityKind.Mcp ? McpPermissions.Manage : AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(() => capabilityService.SetCatalogEnabledAsync(kind, isEnabled, expectedRevision, ct));
    }

    /// <summary>
    /// Persists the runtime switch for one capability entry without rebuilding management.
    /// </summary>
    public async Task<Result> SetEntryEnabledAsync(
        AgentCapabilityKind kind,
        string name,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(kind == AgentCapabilityKind.Mcp ? McpPermissions.Manage : AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(() => capabilityService.SetEntryEnabledAsync(kind, name, isEnabled, expectedRevision, ct));
    }

    /// <summary>
    /// Persists whether a skill should be exposed as an MCP server on the next host startup without rebuilding management.
    /// </summary>
    public async Task<Result> SetSkillMcpServerEnabledAsync(
        string skillName,
        bool isEnabled,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(AIPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteAsync(() => capabilityService.SetSkillMcpServerEnabledAsync(skillName, isEnabled, expectedRevision, ct));
    }

    private static async Task<Result> ExecuteAsync(Func<Task<OptionsWriteResult>> operation)
    {
        try
        {
            var saved = await operation();
            return saved.RequiresReview() ? Result.Success().WithMessage(AISettingsEditing.ReviewMessage) : Result.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AISettingsEditException ex) { return Result.Failure(ex.Message, ex.ResultStatus); }
        catch (Exception)
        {
            return Result.Failure("AgentCapability operation failed.");
        }
    }

    private static async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return Result.Success(await operation());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return Result.Failure<T>("AgentCapability operation failed.");
        }
    }
}
