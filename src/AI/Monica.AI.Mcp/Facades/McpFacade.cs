using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.AI.Skills.AgentCapabilities.Abstractions;
using Monica.AI.Skills.AgentCapabilities.Models;
using Monica.AI.Skills;
using Monica.AI.Skills.Internal;
using Monica.Core.Configuration;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Results;

namespace Monica.AI.Mcp.Facades;

/// <summary>
/// UI-facing entry point for MCP connectivity, user-managed external client profiles, and agent skill pack export.
/// </summary>
public sealed class McpFacade
{
    private readonly ExternalMcpProfileCatalog profiles;
    private readonly IOptionsEditor<OptionsMcpClients>? editor;
    private readonly MonicaMcpCatalog catalog;
    private readonly IAgentCapabilityService capabilityService;
    private readonly McpSkillPackExporter skillPackExporter;
    private readonly ILogger<McpFacade> logger;

    private readonly IPermissionAuthorizer authorizer;

    internal McpFacade(
        IPermissionAuthorizer authorizer,
        ExternalMcpProfileCatalog profiles,
        IOptionsEditor<OptionsMcpClients>? editor,
        MonicaMcpCatalog catalog,
        IAgentCapabilityService capabilityService,
        McpSkillPackExporter skillPackExporter,
        ILogger<McpFacade> logger)
    {
        this.authorizer = authorizer;
        this.profiles = profiles;
        this.editor = editor;
        this.catalog = catalog;
        this.capabilityService = capabilityService;
        this.skillPackExporter = skillPackExporter;
        this.logger = logger;
    }

    /// <summary>Reads host publication decisions, including excluded tools. Requires Mcp.Manage.</summary>
    public async Task<Result<ToolManifest>> GetToolManifestAsync(string serverName, CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ToolManifest>();
        return catalog.FindLocalServer(serverName) is { } entry
            ? Result.Success(entry.Manifest)
            : Result.Failure<ToolManifest>("Unknown local MCP server.", ResultStatus.NotFound);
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
            // A draft never inherits stored credentials for a different endpoint.
            if (profile.HasStoredHeaders && profile.Headers.Count == 0 && !profile.ClearStoredHeaders)
            {
                var saved = profiles.Current.Profiles.Single(row =>
                    string.Equals(row.Name, profile.Name.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(row.Endpoint, profile.Endpoint.Trim(), StringComparison.Ordinal));
                var connection = profiles.Resolve(saved);
                profile = profile with { Headers = connection.Headers, CannotReadHeaders = connection.CannotReadHeaders };
            }
            return catalog.TestExternalProfileAsync(profile, ct);
        });
    }

    /// <summary>
    /// Saves an external profile and returns only its connection metadata. Supply the reviewed revision
    /// for form edits. Empty headers retain the current set unless explicitly cleared.
    /// Does not read management metadata or write capability enablement state.
    /// </summary>
    public async Task<Result<ExternalMcpClientProfile>> SaveExternalProfileAsync(
        ExternalMcpClientProfile profile,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure<ExternalMcpClientProfile>();

        if (catalog.HasProtectedEntryName(profile.Name.Trim()))
            return Result.Failure<ExternalMcpClientProfile>("A code-defined or local MCP entry cannot be overwritten.", ResultStatus.Conflict);

        var review = false;
        var result = await ExecuteAsync(async () =>
        {
            var normalized = profile.NormalizeForPersistence();
            McpClientSettings? row = null;
            var saved = await editor.CommitAsync(expectedRevision, edit => row = profiles.Stage(edit, normalized),
                $"Save MCP client {normalized.Name}", ct);
            review = saved.RequiresReview();
            if (saved.Status == OptionsWriteStatus.Applied && !await InvalidateAfterSaveAsync()) review = true;
            return row!.ToProfile();
        });
        if (review && result.IsSuccess()) result.Message = AISettingsEditing.ReviewMessage;
        return result;
    }

    /// <summary>
    /// Deletes a user-managed external MCP client profile, invalidates cached clients and tools, and
    /// removes its enablement override. A successful result with a message indicates that the
    /// deletion committed and its propagation or independent override cleanup needs attention.
    /// </summary>
    public async Task<Result> DeleteExternalProfileAsync(
        string name,
        OptionsRevision? expectedRevision = null,
        CancellationToken ct = default)
    {
        var decision = await authorizer.AuthorizeAsync(McpPermissions.Manage, ct: ct);
        if (!decision.IsAllowed) return decision.ToFailure();

        return await ExecuteCommandAsync(async () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            name = name.Trim();
            if (catalog.HasProtectedEntryName(name))
                return Result.Failure("A host-defined MCP entry cannot be deleted.", ResultStatus.Conflict);
            var saved = await editor.CommitAsync(expectedRevision, edit =>
            {
                if (!edit.Value.Profiles.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new KeyNotFoundException();
                edit.RemoveItem(x => x.Profiles, name);
            }, $"Remove MCP client {name}", ct);

            var invalidated = await InvalidateAfterSaveAsync();
            try
            {
                var cleanup = await capabilityService.RemoveEntryOverrideAsync(AgentCapabilityKind.Mcp, name, CancellationToken.None);
                return !invalidated || saved.RequiresReview() || cleanup.RequiresReview()
                    ? Result.Success().WithMessage(AISettingsEditing.ReviewMessage)
                    : Result.Success();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "External MCP profile '{Name}' was deleted but its capability override could not be removed.", name);
                return Result.Success().WithMessage("External MCP profile was deleted, but its capability override could not be removed.");
            }
        });
    }

    /// <summary>
    /// Invalidates external clients and forces discovery of the current profiles, including changes made in the configuration workbench.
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

    private async Task<bool> InvalidateAfterSaveAsync()
    {
        try
        {
            await catalog.InvalidateExternalEntriesAsync();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MCP profiles were saved but cached clients could not be invalidated.");
            return false;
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
        catch (AISettingsEditException ex) { return Result.Failure<T>(ex.Message, ex.ResultStatus); }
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
        catch (AISettingsEditException ex) { return Result.Failure(ex.Message, ex.ResultStatus); }
        catch (KeyNotFoundException) { return Result.Failure("External MCP profile not found.", ResultStatus.NotFound); }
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
