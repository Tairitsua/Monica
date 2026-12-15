using Monica.DevOps.Git.Support;
using Monica.Core.Authorization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.Modules;
using Monica.Core.Results;

namespace Monica.DevOps.Git.Facades;

/// <summary>
/// Facade wrapper for Git operations consumed by UI components.
/// </summary>
public sealed class GitFacade(
    IPermissionAuthorizer authorizer,
    IGitRepositoryService repositoryService,
    IOptions<ModuleGitOption> options,
    ILogger<GitFacade> logger)
{
    private const string ManualSyncDisabledMessage = "Manual Git synchronization is disabled by module configuration.";
    private readonly ModuleGitOption _option = options.Value;
    private readonly GitPresentationPrivacy _privacy = new(options.Value.CredentialRegistrations);

    private GitRepositoryStatus ForDisplay(GitRepositoryStatus status) => new()
    {
        Id = status.Id,
        Provider = status.Provider,
        RemoteUrl = _privacy.Redact(status.RemoteUrl),
        LocalPath = status.LocalPath,
        ResolvedLocalPath = status.ResolvedLocalPath,
        ConfiguredBranch = status.ConfiguredBranch,
        ResolvedBranch = status.ResolvedBranch,
        CredentialId = status.CredentialId,
        State = status.State,
        IsAvailable = status.IsAvailable,
        IsDirty = status.IsDirty,
        CurrentCommit = status.CurrentCommit,
        ProgressStage = status.ProgressStage,
        ProgressPercent = status.ProgressPercent,
        WorkingDirectorySizeBytes = status.WorkingDirectorySizeBytes,
        LastSyncAtUtc = status.LastSyncAtUtc,
        LastSyncMessage = status.LastSyncMessage is null ? null : _privacy.Redact(status.LastSyncMessage),
        LastError = status.LastError is null ? null : _privacy.Redact(status.LastError)
    };

    /// <summary>
    /// Gets all repository snapshots.
    /// </summary>
    public async Task<Result<IReadOnlyList<GitRepositoryStatus>>> GetRepositoriesAsync()
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitRepositoryStatus>>();

        try
        {
            return Result.Success<IReadOnlyList<GitRepositoryStatus>>((await repositoryService.GetRepositoriesAsync()).Select(ForDisplay).ToArray());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load Git repositories");
            return Result.Failure<IReadOnlyList<GitRepositoryStatus>>("Failed to load Git repositories.");
        }
    }

    /// <summary>
    /// Gets a single repository snapshot.
    /// </summary>
    public async Task<Result<GitRepositoryStatus>> GetRepositoryAsync(string repositoryId)
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<GitRepositoryStatus>();

        try
        {
            return Result.Success(ForDisplay(await repositoryService.GetRepositoryAsync(repositoryId)));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load Git repository {RepositoryId}", repositoryId);
            return Result.Failure<GitRepositoryStatus>("Failed to load Git repository.");
        }
    }

    /// <summary>Gets configured sync triggers, independent of working-copy availability.</summary>
    public async Task<Result<IReadOnlyList<GitSyncTrigger>>> GetEnabledSyncTriggersAsync()
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitSyncTrigger>>();

        return Result.Success<IReadOnlyList<GitSyncTrigger>>(_option.EnabledSyncTriggers.Order().ToArray());
    }

    /// <summary>Reads bounded in-memory Git activity independently of disk and credential availability.</summary>
    public async Task<Result<GitSyncHistorySnapshot>> GetSyncHistoryAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<GitSyncHistorySnapshot>();
        return await ReadEvidenceAsync(async () =>
        {
            var history = await repositoryService.GetSyncHistoryAsync(cancellationToken);
            return history with
            {
                Entries = history.Entries.Select(entry => entry.Message is null
                    ? entry : entry with { Message = _privacy.Redact(entry.Message) }).ToArray()
            };
        }, "runtime history");
    }

    /// <summary>Reads repository credential references and cached status without disk or resolver work.</summary>
    public async Task<Result<IReadOnlyList<GitRepositoryReference>>> GetRepositoryReferencesAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.ManageCredentials, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitRepositoryReference>>();
        return await ReadEvidenceAsync(() => repositoryService.GetRepositoryReferencesAsync(cancellationToken), "repository references");
    }

    private async Task<Result<T>> ReadEvidenceAsync<T>(Func<Task<T>> read, string evidenceName)
    {
        try
        {
            return Result.Success(await read());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogError("Failed to load Git {Evidence}: {ErrorType}", evidenceName, exception.GetType().Name);
            return Result.Failure<T>("Git operation failed.");
        }
    }

    /// <summary>
    /// Gets safe credential metadata.
    /// </summary>
    public async Task<Result<IReadOnlyList<GitCredentialInfo>>> GetCredentialsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.ManageCredentials);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitCredentialInfo>>();

        try
        {
            return Result.Success(await repositoryService.GetCredentialsAsync());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load Git credentials");
            return Result.Failure<IReadOnlyList<GitCredentialInfo>>("Failed to load Git credentials.");
        }
    }

    /// <summary>
    /// Gets registered credential resolver metadata.
    /// </summary>
    public async Task<Result<IReadOnlyList<GitCredentialResolverInfo>>> GetCredentialResolversAsync()
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.ManageCredentials);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitCredentialResolverInfo>>();

        try
        {
            return Result.Success(await repositoryService.GetCredentialResolversAsync());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load Git credential resolvers");
            return Result.Failure<IReadOnlyList<GitCredentialResolverInfo>>("Failed to load Git credential resolvers.");
        }
    }

    /// <summary>
    /// Synchronizes a repository.
    /// </summary>
    public async Task<Result<GitSyncResult>> SyncRepositoryAsync(string repositoryId)
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.Sync);
        if (!decision.IsAllowed) return decision.ToFailure<GitSyncResult>();

        if (!_option.IsSyncTriggerEnabled(GitSyncTrigger.Manual))
        {
            return Result.Failure<GitSyncResult>(ManualSyncDisabledMessage);
        }

        return await RunMutationAsync(
            () => repositoryService.SyncRepositoryAsync(repositoryId, GitSyncTrigger.Manual),
            ex => logger.LogError(ex, "Failed to synchronize Git repository {RepositoryId}", repositoryId),
            "Failed to synchronize Git repository");
    }

    /// <summary>
    /// Deletes a local repository working copy.
    /// </summary>
    public async Task<Result<GitRepositoryDeleteResult>> DeleteRepositoryAsync(string repositoryId)
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.Delete);
        if (!decision.IsAllowed) return decision.ToFailure<GitRepositoryDeleteResult>();

        return await RunMutationAsync(
            () => repositoryService.DeleteRepositoryAsync(repositoryId),
            ex => logger.LogError(ex, "Failed to delete Git repository {RepositoryId}", repositoryId),
            "Failed to delete Git repository");
    }

    /// <summary>
    /// Synchronizes all repositories.
    /// </summary>
    public async Task<Result<IReadOnlyList<GitSyncResult>>> SyncAllAsync()
    {
        var decision = await authorizer.AuthorizeAsync(GitPermissions.Sync);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<GitSyncResult>>();

        if (!_option.IsSyncTriggerEnabled(GitSyncTrigger.Manual))
        {
            return Result.Failure<IReadOnlyList<GitSyncResult>>(ManualSyncDisabledMessage);
        }

        return await RunMutationAsync(
            () => repositoryService.SyncAllAsync(GitSyncTrigger.Manual),
            ex => logger.LogError(ex, "Failed to synchronize all Git repositories"),
            "Failed to synchronize all Git repositories");
    }

    private async Task<Result<TResult>> RunMutationAsync<TResult>(
        Func<Task<TResult>> operation,
        Action<Exception> logError,
        string failureMessage)
    {
        try
        {
            return Result.Success(await operation());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logError(ex);
            return Result.Failure<TResult>(failureMessage);
        }
    }
}
