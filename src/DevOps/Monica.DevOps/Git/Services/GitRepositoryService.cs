using System.Diagnostics;
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Monica.DevOps.Git.Events;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Support;
using Monica.EventBus.Abstractions;
using Monica.Modules;

namespace Monica.DevOps.Git.Services;

/// <summary>
/// Default repository synchronization service backed by LibGit2Sharp.
/// </summary>
public sealed class GitRepositoryService(
    IOptions<ModuleGitOption> options,
    GitCredentialManager credentialManager,
    IServiceScopeFactory serviceScopeFactory,
    ILogger<GitRepositoryService> logger,
    TimeProvider? timeProvider = null) : IGitRepositoryService
{
    private readonly ModuleGitOption _option = options.Value;
    private readonly GitSyncHistory _history = new(timeProvider);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly GitPresentationPrivacy _privacy = new(options.Value.CredentialRegistrations);
    private readonly Dictionary<string, GitRepositoryRegistration> _repositories = options.Value
        .RepositoryRegistrations
        .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(x => x.Key, x => x.Last(), StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GitRepositoryRuntimeState> _runtimeStates = options.Value
        .RepositoryRegistrations
        .DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            x => x.Id,
            _ => new GitRepositoryRuntimeState(),
            StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates the default service and records Git activity with the host system clock.</summary>
    public GitRepositoryService(IOptions<ModuleGitOption> options, GitCredentialManager credentialManager,
        IServiceScopeFactory serviceScopeFactory, ILogger<GitRepositoryService> logger)
        : this(options, credentialManager, serviceScopeFactory, logger, null)
    {
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GitRepositoryStatus>> GetRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        var result = new List<GitRepositoryStatus>(_repositories.Count);

        foreach (var registration in _repositories.Values.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(CreateSnapshot(registration));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<GitRepositoryStatus> GetRepositoryAsync(string repositoryId, CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        cancellationToken.ThrowIfCancellationRequested();
        return CreateSnapshot(GetRegistration(repositoryId));
    }

    /// <inheritdoc />
    public Task<GitRepositoryStatus?> FindRepositoryByRemoteUrlAsync(string remoteUrl, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalized = GitRemoteUrlNormalizer.Normalize(remoteUrl);
        var registration = _repositories.Values.FirstOrDefault(x =>
            string.Equals(
                GitRemoteUrlNormalizer.Normalize(x.RemoteUrl),
                normalized,
                StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(registration is null ? null : CreateSnapshot(registration));
    }

    /// <inheritdoc />
    public async Task<GitSyncResult> SyncRepositoryAsync(
        string repositoryId,
        GitSyncTrigger trigger = GitSyncTrigger.Manual,
        CancellationToken cancellationToken = default)
    {
        if (!_option.IsSyncTriggerEnabled(trigger))
        {
            return CreateDisabledSyncResult(repositoryId, trigger);
        }

        var registration = GetRegistration(repositoryId);
        var state = _runtimeStates[registration.Id];
        var gate = GetLock(registration.Id);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var clock = Stopwatch.GetTimestamp();
            var activity = _history.Start(registration, GitHistoryOperation.Sync, trigger, _privacy.Redact(registration.Branch));
            var stage = GitRepositoryProgressStages.Preparing;
            string? resolvedLocalPath = null;
            string? previousCommit = null;
            GitResolvedCredential? resolvedCredential = null;

            try
            {
                resolvedLocalPath = Path.GetFullPath(registration.LocalPath);
                var clone = !Repository.IsValid(resolvedLocalPath);
                if (!clone)
                {
                    using var existing = new Repository(resolvedLocalPath);
                    previousCommit = existing.Head.Tip?.Sha;
                    activity = activity with { PreviousCommit = previousCommit, CurrentCommit = previousCommit };
                    _history.SetTarget(activity);
                }

                state.BeginSync(Directory.Exists(resolvedLocalPath));
                stage = GitRepositoryProgressStages.CredentialLookup;
                state.UpdateOperationProgress(stage, null);
                resolvedCredential = await credentialManager.ResolveAsync(registration, cancellationToken);

                stage = clone ? GitRepositoryProgressStages.Cloning : GitRepositoryProgressStages.Preparing;
                using var repository = OpenOrCloneRepository(
                    registration,
                    resolvedLocalPath,
                    clone,
                    resolvedCredential,
                    state,
                    cancellationToken);

                var remote = repository.Network.Remotes["origin"]
                             ?? repository.Network.Remotes.FirstOrDefault()
                             ?? throw new InvalidOperationException(
                                 $"Repository '{registration.Id}' does not contain a Git remote.");

                stage = GitRepositoryProgressStages.Fetching;
                FetchRemote(repository, remote, resolvedCredential, state, cancellationToken);

                stage = GitRepositoryProgressStages.Checkout;
                var targetBranchName = ResolveTargetBranchName(repository, remote.Name, registration.Branch);
                if (string.IsNullOrWhiteSpace(targetBranchName))
                {
                    throw new InvalidOperationException(
                        $"Unable to determine the target branch for repository '{registration.Id}'.");
                }

                activity = activity with { Branch = _privacy.Redact(targetBranchName) };
                _history.SetTarget(activity);
                var remoteBranch = repository.Branches[$"{remote.Name}/{targetBranchName}"]
                                   ?? throw new InvalidOperationException(
                                       $"Remote branch '{remote.Name}/{targetBranchName}' was not found.");

                var localBranch = repository.Branches[targetBranchName]
                                 ?? repository.CreateBranch(targetBranchName, remoteBranch.Tip);

                var checkoutOptions = new CheckoutOptions
                {
                    CheckoutModifiers = CheckoutModifiers.Force,
                    OnCheckoutProgress = (_, completedSteps, totalSteps) =>
                        UpdateCheckoutProgress(state, completedSteps, totalSteps)
                };

                var wasDirty = repository.RetrieveStatus().IsDirty;
                Commands.Checkout(repository, localBranch, checkoutOptions);
                repository.Reset(ResetMode.Hard, remoteBranch.Tip);
                repository.RemoveUntrackedFiles();

                var currentCommit = repository.Head.Tip?.Sha;
                var hasChanges = !string.Equals(previousCommit, currentCommit, StringComparison.Ordinal);
                var syncMessage = BuildSyncMessage(trigger, hasChanges, wasDirty);
                state.CompleteSync(currentCommit, repository.RetrieveStatus().IsDirty, targetBranchName, syncMessage, _clock.GetUtcNow());
                _history.Complete(activity with
                {
                    Outcome = hasChanges ? GitHistoryOutcome.Updated : GitHistoryOutcome.UpToDate,
                    CurrentCommit = currentCommit,
                    ReplacedDirtyWorktree = wasDirty,
                    Message = syncMessage
                }, clock);

                await PublishUpdatedEventAsync(
                    registration,
                    previousCommit,
                    currentCommit,
                    hasChanges,
                    trigger,
                    targetBranchName,
                    cancellationToken);

                logger.LogInformation(
                    "Git repository '{RepositoryId}' synchronized via {Trigger}. Branch={Branch}, Commit={Commit}",
                    registration.Id,
                    trigger,
                    targetBranchName,
                    currentCommit);

                return new GitSyncResult
                {
                    RepositoryId = registration.Id,
                    Trigger = trigger,
                    Success = true,
                    HasChanges = hasChanges,
                    PreviousCommit = previousCommit,
                    CurrentCommit = currentCommit,
                    Message = syncMessage
                };
            }
            catch (Exception ex)
            {
                var message = _privacy.Redact(ex.Message, resolvedCredential?.Secret);
                var currentCommit = TryReadCommit(resolvedLocalPath);
                state.MarkFailed(message);
                _history.Complete(activity with
                {
                    Outcome = GitHistoryOutcome.Failed,
                    CurrentCommit = currentCommit,
                    FailedStage = stage,
                    Message = message
                }, clock);

                logger.LogError("Git repository '{RepositoryId}' failed during {Stage}: {Message}",
                    registration.Id, stage, message);

                return new GitSyncResult
                {
                    RepositoryId = registration.Id,
                    Trigger = trigger,
                    Success = false,
                    HasChanges = false,
                    PreviousCommit = previousCommit,
                    CurrentCommit = currentCommit,
                    FailedStage = stage,
                    Message = message
                };
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<GitRepositoryDeleteResult> DeleteRepositoryAsync(
        string repositoryId,
        CancellationToken cancellationToken = default)
    {
        var registration = GetRegistration(repositoryId);
        var state = _runtimeStates[registration.Id];
        var gate = GetLock(registration.Id);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            var clock = Stopwatch.GetTimestamp();
            var snapshot = state.Capture();
            var activity = _history.Start(registration, GitHistoryOperation.DeleteLocal, null,
                _privacy.Redact(snapshot.ResolvedBranch ?? registration.Branch));
            var resolvedLocalPath = registration.LocalPath;
            var pathExisted = false;

            try
            {
                resolvedLocalPath = Path.GetFullPath(registration.LocalPath);
                pathExisted = Directory.Exists(resolvedLocalPath);
                activity = activity with { LocalPathExisted = pathExisted, PreviousCommit = TryReadCommit(resolvedLocalPath) };
                _history.SetTarget(activity);
                if (File.Exists(resolvedLocalPath))
                {
                    throw new InvalidOperationException(
                        $"Local path '{resolvedLocalPath}' is a file and cannot be deleted as a repository directory.");
                }

                state.BeginDeletion();

                if (pathExisted)
                {
                    await DeleteDirectoryAsync(resolvedLocalPath, cancellationToken);
                }

                var deleteMessage = BuildDeleteMessage(pathExisted);

                state.CompleteDeletion(deleteMessage);
                _history.Complete(activity with { Outcome = GitHistoryOutcome.Deleted, Message = deleteMessage }, clock);
                await PublishDeletedEventAsync(registration.Id, resolvedLocalPath, pathExisted, cancellationToken);

                logger.LogInformation(
                    "Deleted local Git repository working copy '{RepositoryId}' at '{LocalPath}'",
                    registration.Id,
                    resolvedLocalPath);

                return new GitRepositoryDeleteResult
                {
                    RepositoryId = registration.Id,
                    ResolvedLocalPath = resolvedLocalPath,
                    Success = true,
                    PathExisted = pathExisted,
                    Message = deleteMessage
                };
            }
            catch (Exception ex)
            {
                var message = _privacy.Redact(ex.Message);
                state.MarkFailed(message);
                _history.Complete(activity with
                {
                    Outcome = GitHistoryOutcome.Failed,
                    CurrentCommit = TryReadCommit(resolvedLocalPath),
                    FailedStage = GitRepositoryProgressStages.Deleting,
                    Message = message
                }, clock);

                logger.LogError("Failed to delete local Git repository '{RepositoryId}': {Message}", registration.Id, message);

                return new GitRepositoryDeleteResult
                {
                    RepositoryId = registration.Id,
                    ResolvedLocalPath = resolvedLocalPath,
                    Success = false,
                    PathExisted = pathExisted,
                    Message = message
                };
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GitSyncResult>> SyncAllAsync(
        GitSyncTrigger trigger = GitSyncTrigger.Manual,
        CancellationToken cancellationToken = default)
    {
        if (!_option.IsSyncTriggerEnabled(trigger))
        {
            return _repositories.Keys
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(repositoryId => CreateDisabledSyncResult(repositoryId, trigger))
                .ToList();
        }

        var results = new List<GitSyncResult>();

        foreach (var repositoryId in _repositories.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await SyncRepositoryAsync(repositoryId, trigger, cancellationToken));
        }

        return results;
    }

    /// <inheritdoc />
    public Task<GitSyncHistorySnapshot> GetSyncHistoryAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_history.Capture());
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<GitRepositoryReference>> GetRepositoryReferencesAsync(CancellationToken cancellationToken = default)
    {
        var references = new List<GitRepositoryReference>(_repositories.Count);
        foreach (var registration in _repositories.Values.OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _runtimeStates[registration.Id].Capture();
            references.Add(new(registration.Id, registration.CredentialId,
                ResolveDisplayState(snapshot.State, snapshot.IsAvailable), !string.IsNullOrWhiteSpace(snapshot.LastError))
            {
                Provider = _privacy.Redact(registration.Provider),
                Branch = string.IsNullOrWhiteSpace(snapshot.ResolvedBranch ?? registration.Branch)
                    ? null : _privacy.Redact(snapshot.ResolvedBranch ?? registration.Branch),
                LastError = snapshot.LastError,
                LocalChanges = snapshot.IsAvailable && snapshot.IsDirty
            });
        }

        return Task.FromResult<IReadOnlyList<GitRepositoryReference>>(references);
    }

    private static string? TryReadCommit(string? path)
    {
        if (path is null)
            return null;

        try
        {
            if (!Repository.IsValid(path))
                return null;

            using var repository = new Repository(path);
            return repository.Head.Tip?.Sha;
        }
        catch (Exception exception) when (exception is LibGit2SharpException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The primary operation owns the error. An unreadable HEAD supplies no commit evidence.
            return null;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<GitCredentialInfo>> GetCredentialsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(credentialManager.GetCredentialInfos());
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<GitCredentialResolverInfo>> GetCredentialResolversAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(credentialManager.GetResolverInfos());
    }

    private GitRepositoryRegistration GetRegistration(string repositoryId)
    {
        if (_repositories.TryGetValue(repositoryId, out var registration))
        {
            return registration;
        }

        throw new KeyNotFoundException($"Git repository '{repositoryId}' is not registered.");
    }

    private static GitSyncResult CreateDisabledSyncResult(string repositoryId, GitSyncTrigger trigger)
    {
        return new GitSyncResult
        {
            RepositoryId = repositoryId,
            Trigger = trigger,
            Success = false,
            HasChanges = false,
            Message = BuildDisabledSyncMessage(trigger)
        };
    }

    private static string BuildDisabledSyncMessage(GitSyncTrigger trigger)
    {
        return $"Git synchronization triggered by '{trigger}' is disabled by module configuration.";
    }

    private SemaphoreSlim GetLock(string repositoryId)
    {
        lock (_locks)
        {
            if (_locks.TryGetValue(repositoryId, out var gate))
            {
                return gate;
            }

            gate = new SemaphoreSlim(1, 1);
            _locks[repositoryId] = gate;
            return gate;
        }
    }

    private GitRepositoryStatus CreateSnapshot(GitRepositoryRegistration registration)
    {
        var state = _runtimeStates[registration.Id];
        var resolvedLocalPath = Path.GetFullPath(registration.LocalPath);

        RefreshRuntimeStateFromDisk(state, resolvedLocalPath);
        var snapshot = state.Capture();
        var displayState = ResolveDisplayState(snapshot.State, snapshot.IsAvailable);

        return new GitRepositoryStatus
        {
            Id = registration.Id,
            Provider = registration.Provider,
            RemoteUrl = registration.RemoteUrl,
            LocalPath = registration.LocalPath,
            ResolvedLocalPath = resolvedLocalPath,
            ConfiguredBranch = registration.Branch,
            ResolvedBranch = snapshot.ResolvedBranch,
            CredentialId = registration.CredentialId,
            State = displayState,
            IsAvailable = snapshot.IsAvailable,
            IsDirty = snapshot.IsDirty,
            CurrentCommit = snapshot.CurrentCommit,
            ProgressStage = snapshot.ProgressStage,
            ProgressPercent = snapshot.ProgressPercent,
            WorkingDirectorySizeBytes = snapshot.WorkingDirectorySizeBytes,
            LastSyncAtUtc = snapshot.LastSyncAtUtc,
            LastSyncMessage = snapshot.LastSyncMessage,
            LastError = snapshot.LastError
        };
    }

    private static GitRepositorySyncState ResolveDisplayState(GitRepositorySyncState state, bool isAvailable)
    {
        if (state == GitRepositorySyncState.Syncing)
        {
            return GitRepositorySyncState.Syncing;
        }

        return isAvailable ? state : GitRepositorySyncState.NotReady;
    }

    private static void RefreshRuntimeStateFromDisk(GitRepositoryRuntimeState state, string resolvedLocalPath)
    {
        var snapshot = state.Capture();
        if (snapshot.State == GitRepositorySyncState.Syncing)
        {
            // Report disk usage without opening a repository that is changing underneath this read.
            var exists = Directory.Exists(resolvedLocalPath);
            var size = exists ? MeasureWorkingDirectory(resolvedLocalPath, snapshot.WorkingDirectorySizeBytes) : 0;
            if (state.TryRefreshWhileSyncing(exists, size)) return;
        }

        if (!Directory.Exists(resolvedLocalPath) || !Repository.IsValid(resolvedLocalPath))
        {
            state.MarkNotReadyFromDisk();

            return;
        }

        using var repository = new Repository(resolvedLocalPath);
        var isDirty = repository.RetrieveStatus().IsDirty;
        var currentCommit = repository.Head.Tip?.Sha;
        var resolvedBranch = repository.Info.IsHeadDetached
            ? null
            : NormalizeBranchName(repository.Head.FriendlyName);
        state.RefreshFromRepository(resolvedBranch, currentCommit, isDirty, MeasureWorkingDirectory(resolvedLocalPath));
    }

    private static long MeasureWorkingDirectory(string resolvedLocalPath, long fallbackValue = 0)
    {
        try
        {
            long total = 0;
            foreach (var filePath in Directory.EnumerateFiles(resolvedLocalPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(filePath).Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A working copy may change while its status is being read.
                }
            }

            return total;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return fallbackValue;
        }
    }

    private Repository OpenOrCloneRepository(
        GitRepositoryRegistration registration,
        string resolvedLocalPath,
        bool clone,
        GitResolvedCredential? resolvedCredential,
        GitRepositoryRuntimeState state,
        CancellationToken cancellationToken)
    {
        if (clone)
        {
            if (Directory.Exists(resolvedLocalPath)
                && Directory.EnumerateFileSystemEntries(resolvedLocalPath).Any())
            {
                throw new InvalidOperationException(
                    $"Local path '{resolvedLocalPath}' exists but is not an empty Git repository path.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(resolvedLocalPath) ?? resolvedLocalPath);
            state.UpdateOperationProgress(GitRepositoryProgressStages.Cloning, 0d);

            var cloneOptions = new CloneOptions
            {
                BranchName = registration.Branch,
                OnCheckoutProgress = (_, completedSteps, totalSteps) =>
                    UpdateCheckoutProgress(state, completedSteps, totalSteps)
            };

            cloneOptions.FetchOptions.CredentialsProvider = CreateCredentialsProvider(resolvedCredential);
            cloneOptions.FetchOptions.OnTransferProgress = progress =>
                UpdateTransferProgress(state, GitRepositoryProgressStages.Cloning, progress, cancellationToken);

            Repository.Clone(registration.RemoteUrl, resolvedLocalPath, cloneOptions);
        }

        return new Repository(resolvedLocalPath);
    }

    private static string BuildSyncMessage(
        GitSyncTrigger trigger,
        bool hasChanges,
        bool wasDirty)
    {
        var syncMessage = hasChanges
            ? $"Synchronization completed via {trigger}."
            : $"Repository already up to date via {trigger}.";

        if (wasDirty)
        {
            syncMessage += " Local worktree changes were replaced by remote state.";
        }

        return syncMessage;
    }

    private static string BuildDeleteMessage(bool pathExisted)
    {
        return pathExisted
            ? "Local repository deleted. Synchronize to clone again."
            : "Local repository path was already missing. Synchronize to clone again.";
    }

    private static async Task DeleteDirectoryAsync(string directoryPath, CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (!Directory.Exists(directoryPath))
                {
                    return;
                }

                DeleteDirectoryCore(directoryPath);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsRetryableDeleteException(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken);
            }
        }

        if (Directory.Exists(directoryPath))
        {
            DeleteDirectoryCore(directoryPath);
        }
    }

    private static void DeleteDirectoryCore(string directoryPath)
    {
        var directoryInfo = new DirectoryInfo(directoryPath);
        if (!directoryInfo.Exists)
        {
            return;
        }

        foreach (var fileInfo in directoryInfo.EnumerateFiles())
        {
            fileInfo.Attributes = FileAttributes.Normal;
            fileInfo.Delete();
        }

        foreach (var subdirectoryInfo in directoryInfo.EnumerateDirectories())
        {
            if (subdirectoryInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                subdirectoryInfo.Attributes = FileAttributes.Normal;
                subdirectoryInfo.Delete();
                continue;
            }

            DeleteDirectoryCore(subdirectoryInfo.FullName);
        }

        directoryInfo.Attributes = FileAttributes.Normal;
        directoryInfo.Delete();
    }

    private static bool IsRetryableDeleteException(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException;
    }

    private async Task PublishUpdatedEventAsync(
        GitRepositoryRegistration registration,
        string? previousCommit,
        string? currentCommit,
        bool hasChanges,
        GitSyncTrigger trigger,
        string? branch,
        CancellationToken cancellationToken)
    {
        try
        {
            using var eventScope = serviceScopeFactory.CreateScope();
            await eventScope.ServiceProvider.GetRequiredService<ILocalEventBus>().PublishAsync(new GitRepositoryUpdatedEvent(
                registration.Id,
                trigger,
                previousCommit,
                currentCommit,
                hasChanges,
                DateTimeOffset.UtcNow,
                registration.Provider,
                branch), cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to publish Git repository update event for '{RepositoryId}'", registration.Id);
        }
    }

    private async Task PublishDeletedEventAsync(
        string repositoryId,
        string resolvedLocalPath,
        bool pathExisted,
        CancellationToken cancellationToken)
    {
        try
        {
            using var eventScope = serviceScopeFactory.CreateScope();
            await eventScope.ServiceProvider.GetRequiredService<ILocalEventBus>().PublishAsync(
                new GitRepositoryDeletedEvent(repositoryId, resolvedLocalPath, pathExisted, _clock.GetUtcNow()),
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to publish Git repository deleted event for '{RepositoryId}'", repositoryId);
        }
    }

    private static string? ResolveTargetBranchName(
        Repository repository,
        string remoteName,
        string? configuredBranch)
    {
        if (!string.IsNullOrWhiteSpace(configuredBranch))
        {
            return NormalizeBranchName(configuredBranch);
        }

        if (!repository.Info.IsHeadDetached && !string.IsNullOrWhiteSpace(repository.Head.FriendlyName))
        {
            return NormalizeBranchName(repository.Head.FriendlyName);
        }

        if (repository.Refs[$"refs/remotes/{remoteName}/HEAD"] is SymbolicReference remoteHead)
        {
            var prefix = $"refs/remotes/{remoteName}/";
            if (remoteHead.TargetIdentifier.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return remoteHead.TargetIdentifier[prefix.Length..];
            }
        }

        return repository.Branches
            .Where(x => x.IsRemote && x.FriendlyName.StartsWith($"{remoteName}/", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.FriendlyName[(remoteName.Length + 1)..])
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string NormalizeBranchName(string branchName)
    {
        const string headsPrefix = "refs/heads/";
        const string remotesPrefix = "refs/remotes/origin/";

        var normalized = branchName.Trim();
        if (normalized.StartsWith(headsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalized[headsPrefix.Length..];
        }

        if (normalized.StartsWith(remotesPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return normalized[remotesPrefix.Length..];
        }

        return normalized;
    }

    private static void FetchRemote(
        Repository repository,
        Remote remote,
        GitResolvedCredential? resolvedCredential,
        GitRepositoryRuntimeState state,
        CancellationToken cancellationToken)
    {
        state.UpdateOperationProgress(GitRepositoryProgressStages.Fetching, 0d);

        var fetchOptions = new FetchOptions
        {
            CredentialsProvider = CreateCredentialsProvider(resolvedCredential),
            OnTransferProgress = progress =>
                UpdateTransferProgress(state, GitRepositoryProgressStages.Fetching, progress, cancellationToken)
        };

        Commands.Fetch(
            repository,
            remote.Name,
            remote.FetchRefSpecs.Select(x => x.Specification),
            fetchOptions,
            null);
    }

    private static LibGit2Sharp.Handlers.CredentialsHandler? CreateCredentialsProvider(GitResolvedCredential? resolvedCredential)
    {
        return resolvedCredential is null
            ? null
            : (_, _, _) => resolvedCredential.ToLibGitCredential();
    }

    private static bool UpdateTransferProgress(
        GitRepositoryRuntimeState state,
        string progressStage,
        TransferProgress progress,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var completedObjects = Math.Max(progress.ReceivedObjects, progress.IndexedObjects);
        double? progressPercent = progress.TotalObjects > 0
            ? Math.Clamp(completedObjects * 100d / progress.TotalObjects, 0d, 100d)
            : null;

        state.UpdateOperationProgress(progressStage, progressPercent);
        return true;
    }

    private static void UpdateCheckoutProgress(
        GitRepositoryRuntimeState state,
        int completedSteps,
        int totalSteps)
    {
        double? progressPercent = totalSteps > 0
            ? Math.Clamp(completedSteps * 100d / totalSteps, 0d, 100d)
            : null;

        state.UpdateOperationProgress(GitRepositoryProgressStages.Checkout, progressPercent);
    }
}
