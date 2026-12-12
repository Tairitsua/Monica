using LibGit2Sharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Services;
using Monica.Modules;
using Xunit;

namespace Test.Monica.DevOps.Git.Services;

public sealed class GitRepositoryHistoryTests
{
    [Fact]
    public async Task GetSyncHistoryAsync_WhenWorkingCopyIsClonedResetAndDeleted_ShouldRetainTheActualTransitions()
    {
        var root = Directory.CreateTempSubdirectory("monica-git-history-");
        try
        {
            var sourcePath = Path.Combine(root.FullName, "remote");
            Repository.Init(sourcePath);
            var head = SeedCommit(sourcePath, "first");
            var local = Path.Combine(root.FullName, "worktree");
            var options = new ModuleGitOption
            {
                RepositoryRegistrations = [new() { Id = "repo", LocalPath = local, RemoteUrl = sourcePath, Branch = head.Branch }]
            };
            using var provider = new ServiceCollection().BuildServiceProvider();
            var service = Create(options, provider);

            Assert.True((await service.SyncRepositoryAsync("repo", GitSyncTrigger.Startup, TestContext.Current.CancellationToken)).Success);
            var next = SeedCommit(sourcePath, "second");
            File.WriteAllText(Path.Combine(local, "README.md"), "local changes");
            File.WriteAllText(Path.Combine(local, "untracked.txt"), "local-only content");
            Assert.True((await service.SyncRepositoryAsync("repo", GitSyncTrigger.Webhook, TestContext.Current.CancellationToken)).Success);
            Assert.True((await service.SyncRepositoryAsync("repo", cancellationToken: TestContext.Current.CancellationToken)).Success);
            Assert.True((await service.DeleteRepositoryAsync("repo", TestContext.Current.CancellationToken)).Success);

            var history = await service.GetSyncHistoryAsync(TestContext.Current.CancellationToken);
            Assert.Collection(history.Entries,
                deleted =>
                {
                    Assert.Equal(GitHistoryOutcome.Deleted, deleted.Outcome);
                    Assert.Equal(GitHistoryOperation.DeleteLocal, deleted.Operation);
                    Assert.Null(deleted.Trigger);
                    Assert.Equal(next.Commit, deleted.PreviousCommit);
                    Assert.Null(deleted.CurrentCommit);
                },
                unchanged =>
                {
                    Assert.Equal(GitHistoryOutcome.UpToDate, unchanged.Outcome);
                    Assert.Equal(next.Commit, unchanged.PreviousCommit);
                    Assert.Equal(next.Commit, unchanged.CurrentCommit);
                },
                updated =>
                {
                    Assert.Equal(GitHistoryOutcome.Updated, updated.Outcome);
                    Assert.Equal(GitSyncTrigger.Webhook, updated.Trigger);
                    Assert.Equal(head.Commit, updated.PreviousCommit);
                    Assert.Equal(next.Commit, updated.CurrentCommit);
                    Assert.True(updated.ReplacedDirtyWorktree);
                },
                cloned =>
                {
                    Assert.Equal(GitHistoryOutcome.Updated, cloned.Outcome);
                    Assert.Equal(GitSyncTrigger.Startup, cloned.Trigger);
                    Assert.Null(cloned.PreviousCommit);
                    Assert.Equal(head.Commit, cloned.CurrentCommit);
                });
            Assert.All(history.Entries, entry =>
            {
                Assert.True(entry.StartedAtUtc >= history.HostStartedAtUtc);
                Assert.True(entry.CompletedAtUtc >= entry.StartedAtUtc);
                Assert.True(entry.DurationMilliseconds >= 0);
            });
            Assert.False(Directory.Exists(local));
            Assert.NotNull((await service.GetRepositoryAsync("repo", TestContext.Current.CancellationToken)).LastSyncAtUtc);
        }
        finally
        {
            DeleteTestRepository(root);
        }
    }

    [Fact]
    public async Task GetSyncHistoryAsync_WhenCredentialResolutionFails_ShouldReplaceTheActiveRecordAndRedactEvidence()
    {
        var root = Directory.CreateTempSubdirectory("monica-git-active-");
        try
        {
            const string secret = "review-only-secret";
            var resolver = new DeferredResolver();
            using var provider = new ServiceCollection().BuildServiceProvider();
            var options = new ModuleGitOption
            {
                CredentialRegistrations = [new() { Id = "configured", AuthenticationType = GitAuthenticationType.Token, Token = secret }],
                RepositoryRegistrations = [new() { Id = "repo", CredentialId = "configured",
                    RemoteUrl = "https://example.invalid/no-network", LocalPath = Path.Combine(root.FullName, "absent") }]
            };
            var service = Create(options, provider, resolver);
            var operation = service.SyncRepositoryAsync("repo", cancellationToken: TestContext.Current.CancellationToken);
            await resolver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var active = Assert.Single((await service.GetSyncHistoryAsync(TestContext.Current.CancellationToken)).Entries);
            Assert.Equal(GitHistoryOutcome.Syncing, active.Outcome);
            Assert.Null(active.CompletedAtUtc);

            resolver.Completion.SetException(new InvalidOperationException($"https://user:demo@example.invalid/path?token=private {secret}"));
            var result = await operation;
            Assert.False(result.Success);
            Assert.Equal(GitRepositoryProgressStages.CredentialLookup, result.FailedStage);
            var failed = Assert.Single((await service.GetSyncHistoryAsync(TestContext.Current.CancellationToken)).Entries);
            Assert.Equal(active.Id, failed.Id);
            Assert.Equal(GitHistoryOutcome.Failed, failed.Outcome);
            Assert.DoesNotContain(secret, failed.Message);
            Assert.DoesNotContain("user:demo", failed.Message);
            Assert.DoesNotContain("token=private", failed.Message);
            Assert.Contains("[redacted]", failed.Message);
            var reference = Assert.Single(await service.GetRepositoryReferencesAsync(TestContext.Current.CancellationToken));
            Assert.Equal("configured", reference.CredentialId);
            Assert.Equal(GitRepositorySyncState.NotReady, reference.State);
            Assert.True(reference.HasError);
            Assert.Equal(failed.Message, reference.LastError);
        }
        finally
        {
            DeleteTestRepository(root);
        }
    }

    [Fact]
    public async Task GetRepositoryAsync_WhenLocalFilesChange_ShouldRefreshWorkingDirectorySizeWithoutSyncing()
    {
        var root = Directory.CreateTempSubdirectory("monica-git-size-");
        try
        {
            Repository.Init(root.FullName);
            var options = new ModuleGitOption
            {
                RepositoryRegistrations = [new() { Id = "repo", LocalPath = root.FullName, RemoteUrl = "unused" }]
            };
            using var provider = new ServiceCollection().BuildServiceProvider();
            var service = Create(options, provider);
            var before = await service.GetRepositoryAsync("repo", TestContext.Current.CancellationToken);
            File.WriteAllText(Path.Combine(root.FullName, "untracked.txt"), "abc");
            var after = await service.GetRepositoryAsync("repo", TestContext.Current.CancellationToken);

            Assert.True(before.WorkingDirectorySizeBytes > 0);
            Assert.Equal(before.WorkingDirectorySizeBytes + 3, after.WorkingDirectorySizeBytes);
        }
        finally
        {
            DeleteTestRepository(root);
        }
    }

    [Fact]
    public async Task GetRepositoryReferencesAsync_WhenLocalPathCannotBeOpened_ShouldReturnRegisteredReferenceWithoutDiskAccess()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var options = new ModuleGitOption
        {
            RepositoryRegistrations = [new()
            {
                Id = "unavailable",
                CredentialId = "operator-token",
                LocalPath = "\0",
                RemoteUrl = "https://example.invalid/no-network"
            }]
        };
        var service = Create(options, provider);
        var token = TestContext.Current.CancellationToken;

        var entry = Assert.Single(await service.GetRepositoryReferencesAsync(token));
        Assert.Equal("unavailable", entry.RepositoryId);
        Assert.Equal("operator-token", entry.CredentialId);
        Assert.Equal(GitRepositorySyncState.NotReady, entry.State);
        Assert.False(entry.HasError);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetRepositoryAsync("unavailable", token));
    }

    [Fact]
    public async Task GetSyncHistoryAsync_WhenRetentionFillsConcurrently_ShouldKeepBothBoundsAndReportEviction()
    {
        var root = Directory.CreateTempSubdirectory("monica-git-retention-");
        try
        {
            using var provider = new ServiceCollection().BuildServiceProvider();
            var options = new ModuleGitOption
            {
                RepositoryRegistrations = Enumerable.Range(0, 10)
                    .Select(index => new GitRepositoryRegistration
                    {
                        Id = $"repo-{index}", LocalPath = Path.Combine(root.FullName, $"absent-{index}"),
                        RemoteUrl = "https://example.invalid/no-network"
                    }).ToList()
            };
            var service = Create(options, provider);
            await Task.WhenAll(options.RepositoryRegistrations.Select(async repo =>
            {
                for (var index = 0; index < 27; index++)
                    Assert.True((await service.DeleteRepositoryAsync(repo.Id, TestContext.Current.CancellationToken)).Success);
            }));
            var history = await service.GetSyncHistoryAsync(TestContext.Current.CancellationToken);
            Assert.Equal(200, history.Entries.Count);
            Assert.Equal(200, history.Entries.Select(entry => entry.Id).Distinct().Count());
            Assert.All(history.Entries.GroupBy(entry => entry.RepositoryId), group => Assert.InRange(group.Count(), 1, 25));
            Assert.NotNull(history.EvictedThroughUtc);
            Assert.DoesNotContain(history.Entries, entry => entry.Outcome != GitHistoryOutcome.Deleted);
        }
        finally
        {
            DeleteTestRepository(root);
        }
    }

    private static void DeleteTestRepository(DirectoryInfo root)
    {
        // LibGit2Sharp creates read-only objects on Windows. Normalize files in this test-owned tree.
        foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
            if (file.IsReadOnly)
                file.IsReadOnly = false;
        root.Delete(recursive: true);
    }

    private static GitRepositoryService Create(ModuleGitOption options, ServiceProvider provider, params IGitCredentialResolver[] resolvers)
    {
        var configuration = Options.Create(options);
        return new GitRepositoryService(configuration, new GitCredentialManager(configuration, resolvers),
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<GitRepositoryService>.Instance);
    }

    private static (string Branch, string Commit) SeedCommit(string sourcePath, string content)
    {
        using var source = new Repository(sourcePath);
        File.WriteAllText(Path.Combine(sourcePath, "README.md"), content);
        Commands.Stage(source, "README.md");
        var identity = new Signature("History test", "git-test@example.invalid", DateTimeOffset.UnixEpoch);
        return (source.Head.FriendlyName, source.Commit(content, identity, identity).Sha);
    }

    private sealed class DeferredResolver : IGitCredentialResolver
    {
        public string ResolverId => "deferred";
        public string DisplayName => "Deferred test resolver";
        public int Order => 1;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<GitResolvedCredential?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<GitResolvedCredential?> ResolveAsync(GitCredentialResolutionContext context, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            return new(Completion.Task);
        }
    }
}
