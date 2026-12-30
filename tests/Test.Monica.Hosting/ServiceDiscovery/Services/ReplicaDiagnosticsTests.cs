using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.Results;
using Monica.Locker.Leases;
using Monica.Modules;
using Monica.ServiceDiscovery.Abstractions;
using Monica.ServiceDiscovery.Facades;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.Providers;
using Monica.ServiceDiscovery.Services;
using Monica.ServiceDiscovery.Services.Support;
using Monica.StateStore.Providers.Memory;
using NSubstitute;
using Xunit;

namespace Test.Monica.ServiceDiscovery.Services;

public sealed class ReplicaDiagnosticsTests
{
    private const string App = "order:*";
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public async Task Publication_IsIndependentOfMembershipAndCoalescesPendingHeartbeats()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        var client = new DefaultServiceDiscoveryClientInfo(fixture.Options, fixture.Application);
        var manager = new RegistrationStateManager(fixture.Store, client, Substitute.For<ILeaderElectionService>(),
            fixture.Options, NullLogger<RegistrationStateManager>.Instance, Substitute.For<IExclusiveLeaseStore>(),
            replica: fixture.Run);
        fixture.Store.FailPublish = true;
        Assert.True((await manager.RegisterOrHeartbeatAsync(token)).Success);
        Assert.True((await manager.RegisterOrHeartbeatAsync(token)).Success);
        var member = Assert.Single(await manager.GetAllInstancesAsync(token));
        Assert.Equal(fixture.Run.Publication.RunId, member.Diagnostics!.Publication!.RunId);
        Assert.Null(member.Diagnostics.Publication.PublishedAt);

        using var services = new ServiceCollection().BuildServiceProvider();
        var publisher = fixture.Publisher(services);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var writing = publisher.RunAsync(stop.Token);
        try
        {
            Assert.Equal(1, fixture.Store.Writes);
            Assert.True(fixture.Run.Publication.Failed);
            fixture.Store.FailPublish = false;
            Assert.True((await manager.RegisterOrHeartbeatAsync(token)).Success);
            var retry = Assert.Single(await manager.GetAllInstancesAsync(token));
            Assert.True(retry.Diagnostics!.Publication!.Failed);
            Assert.Equal(member.Diagnostics.Publication.RunId, retry.Diagnostics.Publication.RunId);
            await fixture.Store.Published.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(ReplicaRun.Retention, fixture.Store.Lifetime);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writing);
        }
        Assert.False(fixture.Run.Publication.Failed);
        Assert.Equal(Now, fixture.Run.Publication.PublishedAt);
        Assert.Equal("east", Assert.Single((await fixture.Reader.ReadAsync(App, [fixture.Run.Publication.RunId],
            cancellationToken: token)).Data!.Runs).InstanceId);
    }

    [Fact]
    public void Capture_UsesDirectionalFactsAndActualProbeOnly_WithoutCopyingPrivateEvidence()
    {
        using var fixture = new Fixture();
        var source = Substitute.For<IRuntimeResourceSource>();
        var probe = Substitute.For<IReadinessProbeSource>();
        var monitor = Substitute.For<IExceptionMonitor>();
        var time = Now.UtcDateTime;
        var channel = new RuntimeResource("orders", "private-registration", "private-display", typeof(string), null,
            "worker", "Faulted", RuntimeResourceHealth.Unhealthy, time, time, "private-reason")
        {
            Kind = "DataChannel", Inbound = new(11, time, 4, time.AddMinutes(-14), 1, 0, 0),
            Outbound = new(7, time, 7, time, 0, 0, 0)
        };
        source.GetResources().Returns([channel]);
        monitor.Read("orders", "private-registration", false).Returns(new ExceptionWindow(7, 5, 5, 0, 2, 0, false, time, []));
        using var services = new ServiceCollection().AddSingleton(source).AddSingleton(probe).AddSingleton(monitor).BuildServiceProvider();
        var publisher = fixture.Publisher(services);
        var member = fixture.Member();
        member.Metadata["secret"] = "private-metadata";
        Assert.False(publisher.Capture(member).HasReadinessEndpoint);
        probe.IsMapped.Returns(true);
        Assert.Null(publisher.Capture(member).Readiness);
        probe.Last.Returns(new ReadinessProbeSnapshot(Now, HealthStatus.Healthy, [new("storage", null, HealthStatus.Healthy)], 200));

        var summary = publisher.Capture(member);

        Assert.Equal(200, summary.Readiness!.StatusCode);
        Assert.Null(Assert.Single(summary.Readiness.Entries).RoleId);
        var resource = Assert.Single(summary.Resources);
        Assert.Equal("DataChannel:orders", resource.Key);
        Assert.Equal(RuntimeResourceHealth.Unhealthy, resource.Health);
        Assert.Equal(7, resource.ExceptionCount);
        Assert.Equal(5, resource.RetainedExceptions);
        Assert.Equal(channel.Inbound, resource.Inbound);
        Assert.Equal(channel.Outbound, resource.Outbound);
        var json = JsonSerializer.Serialize(summary);
        Assert.DoesNotContain("private-", json);
        Assert.Equal(resource, Assert.Single(JsonSerializer.Deserialize<ReplicaSummary>(json)!.Resources));
        source.GetResources().Returns(Enumerable.Repeat(channel, 150));
        var large = publisher.Capture(member);
        Assert.True(large.Truncated);
        Assert.Equal(128, large.Resources.Count);
    }

    [Theory]
    [InlineData(ServiceDiscoveryPermissions.View)]
    [InlineData(ObservableInstancePermissions.View)]
    public async Task DeniedReader_CannotScanOrResolveDirectRun(string denied)
    {
        using var fixture = new Fixture(denied);
        var token = TestContext.Current.CancellationToken;
        Assert.False(await fixture.Reader.CanReadAsync(token));
        Assert.True((await fixture.Reader.ReadAsync(App, [Guid.NewGuid()], true, token)).IsFailure());
        Assert.Equal(0, fixture.Store.Scans);
        Assert.Equal(0, fixture.Store.Reads);
    }

    [Fact]
    public async Task DirectRead_ProtectsHealthAndScope_HistoryIsExplicitAndBounded()
    {
        using var fixture = new Fixture(HealthCheckPermissions.View);
        var token = TestContext.Current.CancellationToken;
        var prefix = fixture.Run.Prefix(App);
        Assert.DoesNotContain("*", prefix);
        var sample = new ReplicaSummary(fixture.Run.Scope, App, "east", Guid.CreateVersion7(Now), Now, Now, null,
            [], [new("worker", RoleHealthStatus.Degraded, 2, 1)], true, new(Now, HealthStatus.Unhealthy,
                [new("private-check", "worker", HealthStatus.Unhealthy)], 503), false);
        async Task Save(ReplicaSummary data) => await fixture.Store.SaveStateAsync(prefix + data.RunId.ToString("N"), data, token);
        await Save(sample);
        await Save(sample with { RunId = Guid.NewGuid(), Scope = "other" });
        await Save(sample with { RunId = Guid.NewGuid(), AppId = "other" });
        await Save(sample with { RunId = Guid.NewGuid(), CapturedAt = Now - ReplicaRun.Retention });
        var old = sample with { RunId = Guid.NewGuid(), StartedAt = Now.AddHours(-1) };
        await Save(old);

        var exact = Assert.Single((await fixture.Reader.ReadAsync(App, [sample.RunId], cancellationToken: token)).Data!.Runs);
        Assert.Equal(0, fixture.Store.Scans);
        Assert.Null(exact.Roles);
        Assert.Null(exact.Readiness);
        Assert.Null(exact.HasReadinessEndpoint);
        Assert.NotNull(sample.Readiness);
        Assert.Empty((await fixture.Reader.ReadAsync("other", [sample.RunId], cancellationToken: token)).Data!.Runs);
        var history = (await fixture.Reader.ReadAsync(App, [], true, token)).Data!;
        Assert.Equal(2, history.Runs.Count);
        Assert.Equal(1, fixture.Store.Scans);
        Assert.Contains(history.Runs, run => run.RunId == old.RunId);
        for (var i = 1; i <= 80; i++) await Save(sample with { RunId = Guid.CreateVersion7(Now.AddSeconds(-i)) });
        var truncated = (await fixture.Reader.ReadAsync(App, [], true, token)).Data!;
        Assert.True(truncated.Truncated);
        Assert.InRange(truncated.Runs.Count, 60, 64);
        fixture.Store.FailRead = true;
        Assert.True((await fixture.Reader.ReadAsync(App, [sample.RunId], cancellationToken: token)).IsFailure());
    }

    private sealed class Fixture : IDisposable
    {
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
        internal MonicaApplicationOptions Application { get; } = new() { DeploymentScope = "prod[*]" };
        internal IOptions<ModuleServiceDiscoveryOption> Options { get; } =
            Microsoft.Extensions.Options.Options.Create(new ModuleServiceDiscoveryOption
            {
                EnableReplicaDiagnostics = true, AppId = App, FromInstance = "east"
            });
        internal ReplicaRun Run { get; }
        internal TrackingStore Store { get; }
        internal ReplicaDiagnosticsFacade Reader { get; }

        internal Fixture(string? denied = null)
        {
            _clock.GetUtcNow().Returns(Now);
            Run = new ReplicaRun(Application, Options, _clock);
            Store = new TrackingStore(_cache);
            var authorizer = Substitute.For<IPermissionAuthorizer>();
            authorizer.AuthorizeAsync(Arg.Any<string>(), null, Arg.Any<CancellationToken>())
                .Returns(call => new PermissionDecision(call.ArgAt<string>(0) != denied, PermissionFailureKind.Forbidden, null));
            var permissions = Substitute.For<IPermissionCatalog>();
            permissions.TryGet(HealthCheckPermissions.View, out Arg.Any<PermissionDefinition?>()).Returns(true);
            Reader = new ReplicaDiagnosticsFacade(authorizer, permissions, Run, Store, _clock, NullLogger<ReplicaDiagnosticsFacade>.Instance);
        }

        internal ReplicaPublisher Publisher(IServiceProvider provider) => new(Run, Store, provider, _clock, NullLogger<ReplicaPublisher>.Instance);
        internal InstanceState Member() => new DefaultServiceDiscoveryClientInfo(Options, Application).GetServiceStatus();
        public void Dispose() => _cache.Dispose();
    }

    private sealed class TrackingStore(IMemoryCache cache) : MemoryCacheProvider(cache, NullLogger<MemoryCacheProvider>.Instance)
    {
        internal bool FailPublish, FailRead;
        internal int Reads, Writes, Scans;
        internal TimeSpan? Lifetime;
        internal readonly TaskCompletionSource Published = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<List<string>> ScanKeysAsync(string pattern, CancellationToken cancellationToken = default)
        {
            if (pattern.StartsWith("run:", StringComparison.Ordinal)) Scans++;
            return base.ScanKeysAsync(pattern, cancellationToken);
        }

        public override Task<Dictionary<string, T?>> GetBulkStateAsync<T>(IReadOnlyList<string> keys,
            bool removeEmptyValue = true, CancellationToken cancellationToken = default) where T : default
        {
            Reads++;
            if (FailRead) throw new IOException("Read unavailable");
            return base.GetBulkStateAsync<T>(keys, removeEmptyValue, cancellationToken);
        }

        public override async Task SaveStateAsync<T>(string key, T value, CancellationToken cancellationToken = default, TimeSpan? ttl = null)
        {
            if (value is ReplicaSummary)
            {
                Writes++;
                Lifetime = ttl;
                if (FailPublish) throw new IOException("Publisher unavailable");
            }
            await base.SaveStateAsync(key, value, cancellationToken, ttl);
            if (value is ReplicaSummary) Published.TrySetResult();
        }
    }
}
