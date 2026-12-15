using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.AgentCapabilities.Models;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Results;

namespace Monica.AI.Mcp.Facades;

/// <summary>
/// UI-facing entry point for MCP connectivity, user-managed external client profiles, and agent skill pack export.
/// </summary>
public sealed class McpFacade
{
    private readonly IExternalMcpClientProfileStore profileStore;
    private readonly MonicaMcpCatalog catalog;
    private readonly IAgentCapabilityService capabilityService;
    private readonly McpSkillPackExporter skillPackExporter;
    private readonly ILogger<McpFacade> logger;

    private readonly IPermissionAuthorizer authorizer;

    internal McpFacade(
        IPermissionAuthorizer authorizer,
        IExternalMcpClientProfileStore profileStore,
        MonicaMcpCatalog catalog,
        IAgentCapabilityService capabilityService,
        McpSkillPackExporter skillPackExporter,
        ILogger<McpFacade> logger)
    {
        this.authorizer = authorizer;
        this.profileStore = profileStore;
        this.catalog = catalog;
        this.capabilityService = capabilityService;
        this.skillPackExporter = skillPackExporter;
        this.logger = logger;
    }

    /// <summary>Reads the MCP catalog. Only profile managers receive connection details.</summary>
    public async Task<Result<AgentCapabilityManagementInfo>> GetManagementInfoAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.View, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AgentCapabilityManagementInfo>();

        var manage = (await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct)).IsAllowed;
        return await ExecuteAsync(async () =>
            (await capabilityService.GetManagementInfoAsync(ct)).Project(false, false, true, manage));
    }

    /// <summary>Invalidates discovery and returns the refreshed MCP catalog for a profile manager.</summary>
    public async Task<Result<AgentCapabilityManagementInfo>> RefreshAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<AgentCapabilityManagementInfo>();

        return await ExecuteAsync(async () => (await capabilityService.RefreshAsync(ct)).Project(false, false, true, true));
    }

    /// <summary>
    /// Tests connectivity or local readiness for an MCP catalog entry.
    /// </summary>
    public async Task<Result<McpConnectivityTestResult>> TestConnectivityAsync(
        string name,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<McpConnectivityTestResult>();

        return await ExecuteAsync(async () =>
            await catalog.TestConnectivityAsync(name, ct)
            ?? throw new KeyNotFoundException($"MCP entry '{name}' was not found."));
    }

    /// <summary>
    /// Tests a draft external MCP client profile without saving it.
    /// </summary>
    public async Task<Result<McpConnectivityTestResult>> TestExternalProfileAsync(
        ExternalMcpClientProfile profile,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<McpConnectivityTestResult>();

        return await ExecuteAsync(() =>
        {
            ArgumentNullException.ThrowIfNull(profile);
            return catalog.TestExternalProfileAsync(profile, ct);
        });
    }

    /// <summary>
    /// Saves and returns the normalized user-managed profile, then invalidates cached clients and tools.
    /// Does not read management metadata or write capability enablement state.
    /// </summary>
    public async Task<Result<ExternalMcpClientProfile>> SaveExternalProfileAsync(
        ExternalMcpClientProfile profile,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ExternalMcpClientProfile>();

        if (catalog.HasProtectedEntryName(profile.Name.Trim()))
            return Result.Failure<ExternalMcpClientProfile>("A code-defined or local MCP entry cannot be overwritten.", ResultStatus.Conflict);

        return await ExecuteAsync(async () =>
        {
            var normalized = profile.NormalizeForPersistence();
            await profileStore.SaveAsync(normalized, ct);
            // Once committed, invalidate even if the caller no longer waits for the result.
            await catalog.InvalidateExternalEntriesAsync();
            return normalized;
        });
    }

    /// <summary>
    /// Deletes a user-managed external MCP client profile, invalidates cached clients and tools, and
    /// removes its enablement override. An Ok result with a message means the deletion committed but
    /// the independent override cleanup did not complete; retry the cleanup, not the deletion.
    /// </summary>
    public async Task<Result> DeleteExternalProfileAsync(
        string name,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteCommandAsync(async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (!await profileStore.DeleteAsync(name, ct))
            {
                throw new KeyNotFoundException($"External MCP profile '{name}' was not found.");
            }

            await catalog.InvalidateExternalEntriesAsync();
            try
            {
                await capabilityService.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, name, ct);
                return Result.Success();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "External MCP profile '{Name}' was deleted but its capability override could not be removed.", name);
                return Result.Success().WithMessage("External MCP profile was deleted, but its capability override could not be removed.");
            }
        });
    }

    /// <summary>
    /// Invalidates external clients and forces discovery of the current profiles, including manual file changes.
    /// Does not write capability state or discover unrelated capability sources.
    /// </summary>
    public async Task<Result> ReloadExternalProfilesAsync(CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteCommandAsync(async () =>
        {
            await catalog.ReloadExternalEntriesAsync(ct);
            return Result.Success();
        });
    }

    /// <summary>
    /// Renders the agent skill pack for one local HTTP MCP server and writes it below a target skills directory.
    /// </summary>
    /// <param name="serverName">Logical name of a local HTTP MCP server in the catalog.</param>
    /// <param name="endpointUrl">Absolute HTTP endpoint the pack's helper scripts call by default.</param>
    /// <param name="targetRoot">Directory that receives <c>targetRoot/&lt;skill name&gt;</c>; must not already contain it.</param>
    public async Task<Result<McpSkillPackExportResult>> ExportSkillPackAsync(string serverName, string endpointUrl, string targetRoot)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage);
        if (!decision.IsAllowed) return decision.ToFailure<McpSkillPackExportResult>();

        return Execute(() =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
            ArgumentException.ThrowIfNullOrWhiteSpace(endpointUrl);
            ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
            if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                throw new ArgumentException($"Endpoint URL '{endpointUrl}' must be an absolute HTTP or HTTPS URL.");
            }

            var pack = skillPackExporter.Render(serverName, uri);
            return skillPackExporter.WriteToDirectory(pack, targetRoot);
        });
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
            return Result.Failure<T>("Mcp operation failed.");
        }
    }

    private static async Task<Result> ExecuteCommandAsync(Func<Task<Result>> operation)
    {
        try
        {
            return await operation();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return Result.Failure("Mcp operation failed.");
        }
    }

    private static Result<T> Execute<T>(Func<T> operation)
    {
        try
        {
            return Result.Success<T>(operation());
        }
        catch (Exception)
        {
            return Result.Failure<T>("Mcp operation failed.");
        }
    }
}
