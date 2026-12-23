using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Xunit;

namespace Test.Monica.JobScheduler.Stores.External;

/// <summary>Checks bounded, scope-local list projections on both native providers.</summary>
[Trait("Category", "ExternalDatabase")]
[Collection(ExternalSchedulerDatabaseCollection.NAME)]
public sealed class ExternalJobSchedulerReadTests
{
    [Theory]
    [InlineData(ExternalSchedulerDatabase.POSTGRES)]
    [InlineData(ExternalSchedulerDatabase.VASTBASE)]
    public async Task Summaries_WhenCreationTimesTie_ShouldSelectOneRowPerJobWithoutArguments(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        var counter = new ExternalStoreCommandCounter();
        var fixture = await ExternalSchedulerStoreFixture.CreateWithPoolAsync(provider, token, 4, counter.Interceptors);
        await ExternalSchedulerScenario.RunAsync(fixture, async () =>
        {
            var store = fixture.CreateStore();
            var job = new JobDeclaration
            {
                JobKey = "dispatch", JobName = "Dispatch", JobType = JobType.Triggered, JobArgsKey = "message"
            };
            foreach (var scope in new[] { "local", "remote" })
            foreach (var owner in new[] { "a", "b" })
            {
                await store.SyncOwnerSnapshotAsync(new(scope, owner, [job]), token);
                foreach (var suffix in new[] { "2", "1" })
                    await store.EnqueueAsync(new JobEnqueueRequest
                    {
                        SchedulerScopeKey = scope, OwnerKey = owner, JobKey = job.JobKey, JobArgs = "{}",
                        InstanceId = $"{owner}-{suffix}"
                    }, token);
            }

            await using (var connection = await fixture.Database.OpenConnectionAsync(token))
            {
                await using var arrange = connection.CreateCommand();
                arrange.CommandText = """UPDATE "JobExecutions" SET "CreatedAtUtcTicks" = 100""";
                Assert.Equal(8, await arrange.ExecuteNonQueryAsync(token));
            }

            counter.Reset();
            var page = await store.QueryOperationalSummariesAsync("local", new JobDefinitionQuery(), token);
            Assert.Equal(2, page.Items.Count);
            Assert.All(page.Items, row =>
            {
                Assert.Equal(2, row.QueuedExecutionCount);
                Assert.Equal($"{row.Definition.OwnerKey}-2", row.LatestExecution!.InstanceId);
                Assert.Equal("local", row.LatestExecution.Template.SchedulerScopeKey);
            });
            Assert.Equal(2, counter.CommandsExecuted.Count);

            var ledger = await store.QueryExecutionsAsync(new JobExecutionQuery { SchedulerScopeKey = "local" }, token);
            Assert.Equal(4, ledger.TotalCount);
            Assert.Equal(4, ledger.Items.Count);
            Assert.Equal(3, counter.CommandsExecuted.Count);

            Assert.DoesNotContain(counter.CommandsExecuted, command => command.Contains("JobArgs", StringComparison.Ordinal));

            counter.Reset();
            var query = new JobExecutionQuery { SchedulerScopeKey = "local", PageNumber = 2, PageSize = 2 };
            var full = await store.QueryExecutionsAsync(query, token);
            Assert.Equal(4, full.TotalCount);
            Assert.Equal(2, full.Items.Count);
            Assert.Single(counter.CommandsExecuted);

            var beyond = await store.QueryExecutionsAsync(query with { PageNumber = 4 }, token);
            Assert.Equal(4, beyond.TotalCount);
            Assert.Empty(beyond.Items);
            Assert.DoesNotContain(counter.CommandsExecuted, command => command.Contains("JobArgs", StringComparison.Ordinal));
        });
    }
}
