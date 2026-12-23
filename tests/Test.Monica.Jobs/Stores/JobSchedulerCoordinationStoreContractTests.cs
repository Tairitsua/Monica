using AwesomeAssertions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Services.Support;
using Monica.Locker.Leases;
using Test.Monica.JobScheduler.Stores.Shared;
using Xunit;

namespace Test.Monica.JobScheduler.Stores;

/// <summary>
/// Verifies manifest replacement and coordinator fencing through the public store boundary on both providers.
/// </summary>
public sealed class JobSchedulerCoordinationStoreContractTests
{
    private static readonly DateTimeOffset NOW = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);
    private const string OWNER_COORDINATOR = "owner:" + StoreFixture.OWNER_A;
    private const string MAINTENANCE_COORDINATOR = "maintenance";

    [Fact]
    public void ManifestHash_WhenDeclarationOrderAndNormalizedTextMatch_ShouldReturnTheSameHash()
    {
        var alpha = StoreFixture.TriggeredDeclaration("jobs.alpha") with
        {
            JobName = "Alpha",
            Description = "The alpha job"
        };
        var beta = StoreFixture.RecurringDeclaration("jobs.beta");
        var first = Snapshot(alpha, beta);
        var reordered = Snapshot(beta, alpha with { JobName = " Alpha ", Description = " The alpha job " });

        reordered.ManifestHash.Should().Be(first.ManifestHash);
        Snapshot(alpha with { RetryCount = 1 }, beta).ManifestHash.Should().NotBe(first.ManifestHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncOwnerSnapshotAsync_WhenTheManifestHashMatches_ShouldOnlyRefreshOwnerLiveness(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var snapshot = Snapshot(StoreFixture.TriggeredDeclaration("jobs.alpha"),
            StoreFixture.RecurringDeclaration("jobs.beta"));
        (await fixture.Store.GetOwnerManifestHashAsync(fixture.Scope, StoreFixture.OWNER_A, token)).Should().BeNull();
        var first = await fixture.Store.SyncOwnerSnapshotAsync(snapshot, token);
        first.ContentChanged.Should().BeTrue();
        first.ManifestHash.Should().Be(snapshot.ManifestHash);
        var definition = await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.alpha", token);
        definition.Should().NotBeNull();
        fixture.Time.Advance(TimeSpan.FromSeconds(30));
        var cursor = await fixture.GetDueOccurrenceAsync(StoreFixture.OWNER_A, "jobs.beta");

        var repeated = await fixture.Store.SyncOwnerSnapshotAsync(Snapshot(snapshot.Declarations.Reverse().ToArray()), token);

        repeated.ContentChanged.Should().BeFalse();
        repeated.ManifestHash.Should().Be(first.ManifestHash);
        repeated.PresentCount.Should().Be(2);
        repeated.MarkedAbsentCount.Should().Be(0);
        repeated.ObservedAtUtc.Should().Be(NOW.AddSeconds(30));
        (await fixture.Store.GetOwnerManifestHashAsync(fixture.Scope, StoreFixture.OWNER_A, token))
            .Should().Be(first.ManifestHash);
        var current = await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.alpha", token);
        current!.Declaration.Should().Be(definition!.Declaration);
        current.Policy.Should().Be(definition.Policy);
        var cursorAfter = await fixture.GetDueOccurrenceAsync(StoreFixture.OWNER_A, "jobs.beta");
        cursorAfter.ExpectedVersion.Should().Be(cursor.ExpectedVersion);
        cursorAfter.ExpectedOccurrenceUtc.Should().Be(cursor.ExpectedOccurrenceUtc);
        var owners = await fixture.Store.QueryOwnerSummariesAsync(fixture.Scope, token);
        owners.Should().ContainSingle().Which.LastObservedAtUtc.Should().Be(repeated.ObservedAtUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncOwnerSnapshotAsync_WhenRetainedPolicyConflicts_ShouldRollBackTheWholeOwner(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var job = StoreFixture.RecurringDeclaration("jobs.beta");
        var first = await fixture.SyncAsync(StoreFixture.OWNER_A, job, StoreFixture.TriggeredDeclaration("jobs.old"));
        var definition = await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, job.JobKey, token);
        await fixture.UpdatePolicyAsync(StoreFixture.OWNER_A, job.JobKey, definition!.Policy, new JobPolicyOverrides
        {
            ScheduleOverride = new JobScheduleOverride { EndTimeUtc = new JobScheduleBoundaryOverride { Value = NOW.AddHours(1) } }
        });
        fixture.Time.Advance(TimeSpan.FromMinutes(1));
        var before = await fixture.GetDueOccurrenceAsync(StoreFixture.OWNER_A, job.JobKey);

        Func<Task> publish = () => fixture.SyncAsync(StoreFixture.OWNER_A, StoreFixture.TriggeredDeclaration("jobs.alpha"),
            job with { StartTimeUtc = NOW.AddHours(2) });
        await publish.Should().ThrowAsync<ArgumentException>();

        (await fixture.Store.GetOwnerManifestHashAsync(fixture.Scope, StoreFixture.OWNER_A, token)).Should().Be(first.ManifestHash);
        (await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.old", token))!.IsPresent.Should().BeTrue();
        (await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.alpha", token)).Should().BeNull();
        (await fixture.GetDueOccurrenceAsync(StoreFixture.OWNER_A, job.JobKey)).Should().Be(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncOwnerSnapshotAsync_WhenDeclarationsChange_ShouldReplaceAndPreservePolicy(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var original = Snapshot(StoreFixture.TriggeredDeclaration("jobs.alpha"),
            StoreFixture.TriggeredDeclaration("jobs.beta"));
        var first = await fixture.Store.SyncOwnerSnapshotAsync(original, token);
        var definition = await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.alpha", token);
        var policy = await fixture.UpdatePolicyAsync(StoreFixture.OWNER_A, "jobs.alpha", definition!.Policy,
            new JobPolicyOverrides { MaxConcurrencyOverride = 4 });
        var replacement = Snapshot(original.Declarations[0] with { JobName = "Accepted replacement" },
            StoreFixture.TriggeredDeclaration("jobs.gamma"));
        fixture.Time.Advance(TimeSpan.FromSeconds(5));

        var replaced = await fixture.Store.SyncOwnerSnapshotAsync(replacement, token);

        replaced.ContentChanged.Should().BeTrue();
        replaced.ManifestHash.Should().Be(replacement.ManifestHash).And.NotBe(first.ManifestHash);
        replaced.MarkedAbsentCount.Should().Be(1);
        var current = await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.alpha", token);
        current!.Declaration.JobName.Should().Be("Accepted replacement");
        current.Policy.Should().Be(policy);
        (await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.beta", token))!
            .IsPresent.Should().BeFalse();
        (await fixture.Store.GetDefinitionAsync(fixture.Scope, StoreFixture.OWNER_A, "jobs.gamma", token))!
            .IsPresent.Should().BeTrue();

        var identical = await fixture.Store.SyncOwnerSnapshotAsync(replacement, token);
        identical.ContentChanged.Should().BeFalse();
        identical.ManifestHash.Should().Be(replaced.ManifestHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoordinatorLeases_WhenHeldRenewedAndExpired_ShouldRequireTheCurrentIdentityAndExplicitReacquisition(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var leases = fixture.Store.CoordinatorLeases;
        var resource = new LeaseResource(fixture.Scope, "jobscheduler:" + OWNER_COORDINATOR);
        var duration = TimeSpan.FromSeconds(30);
        var first = await leases.TryAcquireAsync(resource, "worker-a", duration, token);
        first.Should().NotBeNull();
        first!.ConfirmedAtUtc.Should().Be(NOW);
        first.ExpiresAtUtc.Should().Be(NOW.AddSeconds(30));
        first.Identity.TermId.Should().NotBeNullOrWhiteSpace();
        (await leases.TryAcquireAsync(resource, "worker-a", duration, token)).Should().BeNull();
        (await leases.TryRenewAsync(first.Identity with { TermId = "wrong-token" }, duration, token)).Should().BeNull();
        (await leases.TryRenewAsync(first.Identity with { HolderId = "worker-b" }, duration, token)).Should().BeNull();
        (await leases.TryAcquireAsync(new LeaseResource(fixture.Scope, "jobscheduler:owner:" + StoreFixture.OWNER_B),
            "worker-b", duration, token)).Should().NotBeNull();
        (await leases.TryAcquireAsync(new LeaseResource("other-scope", resource.Name),
            "worker-b", duration, token)).Should().NotBeNull();

        fixture.Time.Advance(TimeSpan.FromSeconds(10));
        var renewed = await leases.TryRenewAsync(first.Identity, duration, token);
        renewed.Should().NotBeNull();
        renewed!.Identity.Should().Be(first.Identity);
        renewed.ConfirmedAtUtc.Should().Be(NOW.AddSeconds(10));
        renewed.ExpiresAtUtc.Should().Be(NOW.AddSeconds(40));
        fixture.Time.Advance(TimeSpan.FromSeconds(21));
        (await leases.TryAcquireAsync(resource, "worker-b", duration, token)).Should().BeNull();

        fixture.Time.Advance(TimeSpan.FromSeconds(9));
        (await leases.TryRenewAsync(first.Identity, duration, token)).Should().BeNull();
        var takeover = await leases.TryAcquireAsync(resource, "worker-b", duration, token);
        takeover.Should().NotBeNull();
        takeover!.ConfirmedAtUtc.Should().Be(renewed.ExpiresAtUtc);
        takeover.Identity.HolderId.Should().Be("worker-b");
        takeover.Identity.TermId.Should().NotBe(first.Identity.TermId);
        (await leases.TryRenewAsync(first.Identity, duration, token)).Should().BeNull();
        (await leases.TryReleaseAsync(first.Identity, token)).Should().BeFalse();

        fixture.Time.Advance(TimeSpan.FromSeconds(30));
        (await leases.TryRenewAsync(takeover.Identity, duration, token)).Should().BeNull();
        var reacquired = await leases.TryAcquireAsync(resource, "worker-b", duration, token);
        reacquired.Should().NotBeNull();
        reacquired!.Identity.TermId.Should().NotBe(takeover.Identity.TermId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetSnapshotAsync_WhenReadingOneLease_ShouldIsolateItsResourceAndPreserveExpiredEvidence(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var leases = fixture.Store.CoordinatorLeases;
        var resource = new LeaseResource(fixture.Scope, "jobscheduler:owner:exact");
        await leases.TryAcquireAsync(new(resource.Scope, resource.Name + ":other"), "neighbor", TimeSpan.FromMinutes(1), token);
        await leases.TryAcquireAsync(new("other-scope", resource.Name), "other-scope", TimeSpan.FromMinutes(1), token);

        var missing = await leases.GetSnapshotAsync(resource, token);
        missing.ObservedAtUtc.Should().Be(NOW);
        missing.Leases.Should().BeEmpty();

        var grant = (await leases.TryAcquireAsync(resource, "holder", TimeSpan.FromSeconds(30), token))!;
        fixture.Time.Advance(TimeSpan.FromSeconds(10));
        var live = await leases.GetSnapshotAsync(resource, token);
        live.ObservedAtUtc.Should().Be(NOW.AddSeconds(10));
        var observation = live.Leases.Should().ContainSingle().Subject;
        observation.Resource.Should().Be(resource);
        observation.HolderId.Should().Be(grant.Identity.HolderId);
        observation.AcquiredAtUtc.Should().Be(grant.ConfirmedAtUtc);
        observation.ConfirmedAtUtc.Should().Be(grant.ConfirmedAtUtc);
        observation.ExpiresAtUtc.Should().Be(grant.ExpiresAtUtc);

        fixture.Time.Advance(TimeSpan.FromSeconds(21));
        var expired = await leases.GetSnapshotAsync(resource, token);
        expired.ObservedAtUtc.Should().Be(NOW.AddSeconds(31));
        expired.Leases.Should().ContainSingle().Which.Should().Be(observation);
        (await leases.TryRenewAsync(grant.Identity, TimeSpan.FromSeconds(30), token)).Should().BeNull();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            leases.GetSnapshotAsync(resource, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationRevision_PreventsLateReplicaOverwriteAndAllowsDeliberateRollback(bool useEfCore)
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await StoreFixture.CreateAsync(useEfCore, NOW);
        var first = Snapshot(StoreFixture.TriggeredDeclaration("old")) with { PublicationRevision = 1 };
        var next = Snapshot(StoreFixture.TriggeredDeclaration("next")) with { PublicationRevision = 2 };
        await fixture.Store.SyncOwnerSnapshotAsync(first, token);
        await fixture.Store.SyncOwnerSnapshotAsync(next, token);
        var identical = await fixture.Store.SyncOwnerSnapshotAsync(next with { PublicationRevision = 3 }, token);
        Assert.False(identical.ContentChanged);
        var published = Assert.Single(await fixture.Store.QueryOwnerSummariesAsync(fixture.Scope, token));
        Assert.Equal(3L, published.PublicationRevision);
        foreach (var revision in new long?[] { null, 1, 2 })
        {
            var rejected = await fixture.Store.SyncOwnerSnapshotAsync(first with { PublicationRevision = revision }, token);
            Assert.True(rejected.Superseded);
            Assert.Equal(next.ManifestHash, rejected.ManifestHash);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Store.SyncOwnerSnapshotAsync(first with { PublicationRevision = 3 }, token));
        Assert.Equal(next.ManifestHash, await fixture.Store.GetOwnerManifestHashAsync(fixture.Scope, StoreFixture.OWNER_A, token));
        var rollback = await fixture.Store.SyncOwnerSnapshotAsync(first with { PublicationRevision = 4 }, token);
        Assert.True(rollback.ContentChanged);
        Assert.Equal(first.ManifestHash, rollback.ManifestHash);
    }

    private static JobOwnerSnapshot Snapshot(params JobDeclaration[] declarations) =>
        new(StoreFixture.SCOPE, StoreFixture.OWNER_A, declarations);

    private static RecurringScheduleCursorKey CursorKey(string jobKey) => new()
    {
        SchedulerScopeKey = StoreFixture.SCOPE,
        OwnerKey = StoreFixture.OWNER_A,
        JobKey = jobKey
    };
}
