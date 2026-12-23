using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.Authorization;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Services.Support;
using Monica.Modules;
using NSubstitute;
using Test.Monica.JobScheduler.Facades;
using Xunit;

namespace Test.Monica.JobScheduler.Stores.External;

/// <summary>Runs opt-in EF workloads with correctness assertions and diagnostic latency measurements.</summary>
[Trait("Category", "ExternalDatabase")]
[Collection(ExternalSchedulerDatabaseCollection.NAME)]
public sealed class ExternalSchedulerWorkloadTests
{
    private const string SCOPE = "scheduler-workload";
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(3);

    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task StoreWorkload_ShouldReportCommandsAndLatency(string provider)
    {
        var directory = Environment.GetEnvironmentVariable("MONICA_JOBSCHEDULER_PERF_DIR");
        if (string.IsNullOrEmpty(directory)) Assert.Skip("Set MONICA_JOBSCHEDULER_PERF_DIR to an existing output directory.");
        var token = TestContext.Current.CancellationToken;
        var counter = new ExternalStoreCommandCounter();
        var fixture = await ExternalSchedulerStoreFixture.CreateWithPoolAsync(provider, token, 8, counter.Interceptors);
        var measurements = new List<object>();
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            var store = fixture.CreateStore();
            var owners = Enumerable.Range(0, 29).Select(i => $"owner-{i}").ToArray();
            var job = new JobDeclaration
            {
                JobKey = "on-demand", JobName = "Dispatch", JobType = JobType.Triggered,
                JobArgsKey = "payload", MaxConcurrency = 32
            };
            var contracts = new Dictionary<string, JobDeclaration> { [job.JobKey] = job };
            for (var i = 0; i < owners.Length; i++)
            {
                var jobs = Enumerable.Range(0, i < 11 ? 2 : 1).Select(j => new JobDeclaration
                {
                    JobKey = $"schedule-{j}", JobName = "Future", JobType = JobType.Recurring,
                    CronExpression = "0 0 * * *", TimeZoneId = "UTC", StartTimeUtc = DateTimeOffset.UtcNow.AddDays(1)
                });
                await store.SyncOwnerSnapshotAsync(new(SCOPE, owners[i], [.. jobs, job]), token);
            }

            await Measure("idle-schedule", 1, 120, async (_, _) =>
            {
                var window = await store.GetScheduleWindowAsync(SCOPE, owners, 100, token);
                Assert.Empty(window.Due);
                Assert.True(window.NextCheckUtc > window.ObservedAtUtc);
            });
            await Measure("idle-queue", 1, 120, async (_, _) =>
                Assert.Empty(await store.GetClaimableOwnersAsync(SCOPE, owners, token)));
            // Distinct stores share the fixture's bounded connection pool. Each host runs both idle polls.
            var replicas = Enumerable.Range(0, 9).Select(_ => fixture.CreateStore()).ToArray();
            await Measure("idle-replica", replicas.Length, 24, async (worker, _) =>
            {
                var scheduler = replicas[worker].GetScheduleWindowAsync(SCOPE, owners, 100, token);
                var workerProbe = replicas[worker].GetClaimableOwnersAsync(SCOPE, owners, token);
                await Task.WhenAll(scheduler, workerProbe);
                Assert.Empty((await scheduler).Due);
                Assert.Empty(await workerProbe);
            });

            // Deliberately expire the same executions across rounds without consuming the lease-loss budget.
            var recovery = new ExpiredLeaseRecoveryRequest
            {
                SchedulerScopeKey = SCOPE, MaxCount = 32, MaxLeaseLossesBeforeFailure = int.MaxValue
            };
            await Measure("idle-recovery", 1, 100, async (_, _) =>
                Assert.Empty(await store.RecoverExpiredLeasesAsync(recovery, token)));

            var requests = owners.Select(owner => new JobClaimRequest
            {
                SchedulerScopeKey = SCOPE, OwnerKey = owner, WorkerInstanceId = "worker-" + owner,
                JobKeys = [job.JobKey], LocalJobs = contracts, LeaseDuration = LeaseDuration, HasCapacityHint = true
            }).ToArray();
            await Measure("enqueue", 4, 48, (worker, index) => store.EnqueueAsync(new JobEnqueueRequest
            {
                SchedulerScopeKey = SCOPE, OwnerKey = owners[worker], JobKey = job.JobKey,
                InstanceId = $"work-{worker}-{index}", JobArgs = "{}", ExpectedJobArgsKey = job.JobArgsKey
            }, token));

            var batch = requests[0] with { MaxCount = recovery.MaxCount };
            var leases = await store.ClaimAsync(batch, token);
            Assert.Equal(batch.MaxCount, leases.Count);
            foreach (var workers in new[] { 1, 8 })
                await Measure("renew", workers, workers == 1 ? 120 : 40, async (worker, _) =>
                    Assert.Equal(JobLeaseRenewalStatus.Active,
                        (await store.RenewLeaseAsync(leases[worker].LeaseKey, LeaseDuration, token)).Status));

            await using (var connection = await fixture.Database.OpenConnectionAsync(token))
            {
                await using var expire = connection.CreateCommand();
                expire.CommandText = """
                    UPDATE "JobExecutions" SET "LeaseExpiresAtUtcTicks" = 0
                    WHERE "SchedulerScopeKey" = 'scheduler-workload' AND "State" = 'Running'
                    """;
                await Measure("recover-32", 1, 5, async (_, _) =>
                {
                    var recovered = await store.RecoverExpiredLeasesAsync(recovery, token);
                    Assert.Equal(batch.MaxCount, recovered.Count);
                    Assert.All(recovered, row => Assert.Equal(JobExecutionState.Queued, row.State));
                }, async index =>
                {
                    if (index != 0) Assert.Equal(batch.MaxCount, (await store.ClaimAsync(batch, token)).Count);
                    Assert.Equal(batch.MaxCount, await expire.ExecuteNonQueryAsync(token));
                });
            }

            var delivered = new HashSet<string>[4];
            for (var i = 0; i < delivered.Length; i++) delivered[i] = new(StringComparer.Ordinal);
            await Measure("probe-claim-complete", 4, 48, async (worker, _) =>
            {
                Assert.Contains(owners[worker], await store.GetClaimableOwnersAsync(SCOPE, owners, token));
                var lease = Assert.Single(await store.ClaimAsync(requests[worker], token));
                Assert.True(delivered[worker].Add(lease.Execution.InstanceId));
                var result = await store.CompleteAttemptAsync(new JobAttemptCompletion
                {
                    LeaseKey = lease.LeaseKey, Outcome = JobAttemptOutcome.Succeeded
                }, token);
                Assert.Equal(JobAttemptCompletionStatus.Applied, result.Status);
            });
            Assert.Empty(await store.GetClaimableOwnersAsync(SCOPE, owners, token));

            var facade = new JobSchedulerFacade(store, Options.Create(new ModuleJobSchedulerOption
            {
                SchedulerScopeKey = SCOPE, ProjectName = owners[0]
            }), TimeProvider.System, new JobSchedulerRuntimeState(), NullLogger<JobSchedulerFacade>.Instance,
                SchedulerTestPermissions.AllowAll(), Substitute.For<IPermissionCatalog>());
            await Measure("overview", 1, 45, async (_, _) =>
            {
                var overview = (await facade.GetOverviewAsync(token)).Data;
                Assert.NotNull(overview);
                Assert.Equal(69, overview.TotalDefinitionCount);
                Assert.Equal(69, overview.Definitions.Count);
            });
            await Measure("catalog", 1, 24, async (_, _) =>
            {
                var page = (await facade.QueryOperationalSummariesAsync(new JobDefinitionQuery
                {
                    PageSize = 200, SortField = JobDefinitionSortField.OwnerKey
                }, token)).Data;
                Assert.NotNull(page);
                Assert.Equal(69, page.TotalCount);
                Assert.Equal(69, page.Items.Count);
                Assert.Equal(4, page.Items.Count(row => row.LatestExecution is not null));
                Assert.Equal(40, page.Items.Count(row => row.NextOccurrenceUtc.HasValue));
            });

            var completed = delivered.Sum(ids => ids.Count);
            Assert.Equal(196, completed);
            var ledger = new JobExecutionQuery { SchedulerScopeKey = SCOPE, PageSize = 200 };
            await Measure("ledger", 1, 120, async (_, _) =>
            {
                var page = (await facade.QueryExecutionsAsync(ledger, token)).Data;
                Assert.NotNull(page);
                Assert.Equal(completed, page.TotalCount);
                Assert.Equal(page.TotalCount, page.Items.Count);
            });

            var fullPage = ledger with { PageSize = 64 };
            await Measure("ledger-full", 1, 100, async (_, _) =>
            {
                var page = (await facade.QueryExecutionsAsync(fullPage, token)).Data;
                Assert.NotNull(page);
                Assert.Equal(completed, page.TotalCount);
                Assert.Equal(64, page.Items.Count);
            });

            var now = leases[0].GrantedAtUtc;
            var range = new JobExecutionAnalyticsQuery { StartTimeUtc = now.AddHours(-1), EndTimeUtc = now.AddHours(1) };
            await Measure("analytics", 1, 24, async (_, _) =>
            {
                var stats = (await facade.GetExecutionAnalyticsAsync(range, token)).Data;
                Assert.NotNull(stats);
                Assert.Equal(completed, stats.CompletedTerminalCount);
                Assert.Equal(4, stats.SlowestExecutions.Count);
                Assert.Equal(4, stats.TopJobsByVolume.Count);
                Assert.Empty(stats.TopJobsByFailures);
            });

            var empty = range with { OwnerKey = owners[^1] };
            await Measure("analytics-empty", 1, 24, async (_, _) =>
            {
                var stats = (await facade.GetExecutionAnalyticsAsync(empty, token)).Data;
                Assert.NotNull(stats);
                Assert.Equal(0, stats.CompletedTerminalCount);
                Assert.Empty(stats.TopJobsByVolume);
                Assert.Empty(stats.SlowestExecutions);
            });
        });

        await File.WriteAllTextAsync(Path.Combine(directory, $"scheduler-{provider}.json"), JsonSerializer.Serialize(new
        {
            fixture.Database.ServerVersion, measurements
        }), token);

        async Task Measure(string name, int workers, int iterations, Func<int, int, Task> run, Func<int, Task>? prepare = null)
        {
            // Exclude a warm-up round and, for recovery, each arrangement of already-expired rows.
            var samples = new double[workers * iterations];
            var elapsed = new Stopwatch();
            var commands = 0;
            var transactions = 0;
            for (var i = 0; i <= iterations; i++)
            {
                if (prepare is not null) await prepare(i);
                counter.Reset();
                if (i > 0) elapsed.Start();
                await Task.WhenAll(Enumerable.Range(0, workers).Select(async worker =>
                {
                    var started = Stopwatch.GetTimestamp();
                    await run(worker, i);
                    if (i > 0) samples[(i - 1) * workers + worker] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                }));
                if (i == 0) continue;
                elapsed.Stop();
                commands += counter.CommandsExecuted.Count;
                transactions += counter.TransactionStarts;
            }

            Array.Sort(samples);
            measurements.Add(new
            {
                name, workers, operations = samples.Length, commands, transactions,
                perSecond = samples.Length / elapsed.Elapsed.TotalSeconds,
                p50Ms = samples[(samples.Length - 1) / 2], p95Ms = samples[(int)Math.Ceiling(samples.Length * 0.95) - 1]
            });
        }
    }
}
