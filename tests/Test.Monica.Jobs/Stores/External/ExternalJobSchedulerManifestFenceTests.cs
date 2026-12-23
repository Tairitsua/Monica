using System.Data.Common;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Xunit;

namespace Test.Monica.JobScheduler.Stores.External;

/// <summary>
/// Verifies that manifest replacement and claiming linearize at the same job definition row.
/// </summary>
[Trait("Category", "ExternalDatabase")]
[Collection(ExternalSchedulerDatabaseCollection.NAME)]
public sealed class ExternalJobSchedulerManifestFenceTests
{
    private const string SCOPE = "external-manifest-fence";
    private const string OWNER = "manifest-owner";
    private const string JOB = "manifest-job";
    private const string INSTANCE = "queued-before-replacement";

    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task ClaimAsync_WhenManifestChangesBeforeJobLockAcquisition_ShouldAllowCompatibleClaims(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var pause = new ClaimJobLockPause();
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token, pause);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            var claimant = fixture.CreateStore();
            var publisher = fixture.CreateStore();
            var declaration = new JobDeclaration
            {
                JobKey = JOB, JobName = "original declaration", JobType = JobType.Triggered,
                JobArgsKey = "test-args", MaxConcurrency = 1
            };
            var first = await publisher.SyncOwnerSnapshotAsync(new JobOwnerSnapshot(SCOPE, OWNER, [declaration]), token);
            await publisher.EnqueueAsync(new JobEnqueueRequest
            {
                SchedulerScopeKey = SCOPE, OwnerKey = OWNER, JobKey = JOB, InstanceId = INSTANCE, JobArgs = "{}"
            }, token);

            pause.Arm();
            var pendingClaim = claimant.ClaimAsync(new JobClaimRequest
            {
                SchedulerScopeKey = SCOPE, OwnerKey = OWNER, JobKeys = [JOB], WorkerInstanceId = "stale-manifest-worker",
                LocalJobs = new Dictionary<string, JobDeclaration> { [JOB] = declaration }, MaxCount = 1, LeaseDuration = TimeSpan.FromMinutes(2)
            }, token);
            Exception? operationError = null;
            try
            {
                await pause.Reached.WaitAsync(TimeSpan.FromSeconds(4), token);
                // The Claim has not sent its job lock statement. This independently committed publication must be
                // visible when Claim locks the definition, even if Claim read H1 before it reached this barrier.
                var replacement = await publisher.SyncOwnerSnapshotAsync(new JobOwnerSnapshot(SCOPE, OWNER,
                    [declaration with { JobName = "replacement declaration" }]), token);
                replacement.ContentChanged.Should().BeTrue();
                replacement.ManifestHash.Should().NotBe(first.ManifestHash);

                pause.Resume();
                (await pendingClaim).Should().ContainSingle();
                var execution = await publisher.GetExecutionAsync(SCOPE, INSTANCE, token);
                execution.Should().NotBeNull();
                execution!.State.Should().Be(JobExecutionState.Running);
                execution.ExecutionAttempt.Should().Be(1);
                (await publisher.GetOwnerManifestHashAsync(SCOPE, OWNER, token)).Should().Be(replacement.ManifestHash);

                await using var connection = await fixture.Database.OpenConnectionAsync(token);
                await using var gate = connection.CreateCommand();
                gate.CommandTimeout = 5;
                gate.CommandText = """
                    SELECT COUNT(*) FROM "JobExecutions"
                    WHERE "SchedulerScopeKey"=@scope AND "OwnerKey"=@owner AND "JobKey"=@job AND "State"='Running'
                    """;
                Add(gate, "scope", SCOPE);
                Add(gate, "owner", OWNER);
                Add(gate, "job", JOB);
                Convert.ToInt32(await gate.ExecuteScalarAsync(token)).Should().Be(1);
            }
            catch (Exception error)
            {
                operationError = error;
                throw;
            }
            finally
            {
                pause.Resume();
                // Drain the real provider operation before fixture pool disposal, retaining the first failure.
                try { await pendingClaim; }
                catch when (operationError is not null) { }
            }
        });
    }

    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task RetireOwner_WhenAClaimIsWaitingForItsJobLock_ShouldFenceTheClaimAndPermitReviewedCleanup(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var pause = new ClaimJobLockPause();
        var fixture = await ExternalSchedulerStoreFixture.CreateAsync(provider, token, pause);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            var claimant = fixture.CreateStore();
            var maintainer = fixture.CreateStore();
            await maintainer.SyncOwnerSnapshotAsync(new(SCOPE, OWNER,
                [new() { JobKey = JOB, JobName = "Retirement race", JobType = JobType.Triggered, JobArgsKey = "Args" }]), token);
            await maintainer.EnqueueAsync(new() { SchedulerScopeKey = SCOPE, OwnerKey = OWNER, JobKey = JOB, InstanceId = INSTANCE, JobArgs = "{}" }, token);
            var preview = await maintainer.PreviewOwnerRetirementAsync(SCOPE, OWNER, token);
            preview.CanRetire.Should().BeTrue();
            pause.Arm();
            // Even a direct store caller without a manifest hash must respect durable retirement.
            var claim = claimant.ClaimAsync(new() { SchedulerScopeKey = SCOPE, OwnerKey = OWNER, JobKeys = [JOB],
                WorkerInstanceId = "stale-worker", MaxCount = 1, LeaseDuration = TimeSpan.FromMinutes(2) }, token);
            Exception? failure = null;
            try
            {
                await pause.Reached.WaitAsync(TimeSpan.FromSeconds(4), token);
                (await maintainer.RetireOwnerAsync(SCOPE, OWNER, preview.Stamp, token)).Status.Should().Be(JobDefinitionMaintenanceStatus.Applied);
                pause.Resume();
                (await claim).Should().BeEmpty();
                var inventory = await maintainer.QueryDefinitionCleanupAsync(SCOPE, new(), token);
                inventory.Counts[JobDefinitionCleanupState.Queued].Should().Be(1);
                var cleanup = await maintainer.PreviewDefinitionCleanupAsync(SCOPE, [new(OWNER, JOB)], true, token);
                (await maintainer.RemoveDefinitionsAsync(SCOPE, cleanup.ToRequest(), token)).Status.Should().Be(JobDefinitionMaintenanceStatus.Applied);
                (await maintainer.GetDefinitionAsync(SCOPE, OWNER, JOB, token)).Should().BeNull();
                var retained = await maintainer.GetExecutionAsync(SCOPE, INSTANCE, token);
                retained!.State.Should().Be(JobExecutionState.Cancelled);
                retained.History.Should().NotBeEmpty();
                (await maintainer.GetOwnerManifestHashAsync(SCOPE, OWNER, token)).Should().NotBeNull();
            }
            catch (Exception exception) { failure = exception; throw; }
            finally
            {
                pause.Resume();
                try { await claim; }
                catch when (failure is not null) { }
            }
        });
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class ClaimJobLockPause : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        internal Task Reached => _reached.Task;
        internal void Arm() => Volatile.Write(ref _armed, 1);
        internal void Resume() => _resume.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("JobDefinitions", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR UPDATE SKIP LOCKED", StringComparison.OrdinalIgnoreCase)
                && Interlocked.CompareExchange(ref _armed, 0, 1) == 1)
            {
                _reached.TrySetResult();
                await _resume.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
