using AwesomeAssertions;
using Monica.ApplicationModel.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Domains.Models;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.UI.State;
using Xunit;

namespace Test.Monica.ServiceDiscovery.UI.State;

public sealed class DiscoveryEvidenceTests
{
    [Theory]
    [InlineData(null, false, true, true, "unknown", null)]
    [InlineData(false, false, true, true, "remote-artifact", null)]
    [InlineData(true, false, true, true, "local-ordinary", null)]
    [InlineData(false, false, false, true, "remote-artifact", "target-offline")]
    [InlineData(true, false, false, true, "local-ordinary", null)]
    [InlineData(false, false, false, false, "remote-artifact", "unlisted")]
    [InlineData(true, true, true, true, "remote-active-owner", null)]
    [InlineData(true, true, false, true, "remote-active-owner", "target-offline")]
    public void Calls_WhenTargetResourcesAreUnhealthy_ShouldAssessOnlyPlacementAndRegistrations(
        bool? includesTarget, bool requiresOwner, bool registered, bool listed, string route, string? risk)
    {
        const string operationId = "Receiver.IContractReceiver.QueryAsync";
        var at = DateTime.UnixEpoch.AddHours(1);
        var host = Instance("query", "query-1", at);
        var source = Instance("peer", "peer-1", at);
        var target = Instance("target", "target-1", at);
        if (includesTarget is { } known)
            source.Diagnostics = new("Peer.Artifact", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(46),
                known ? ["caller", "callee"] : ["caller"], []);
        target.Diagnostics = new("Receiver.Artifact", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(46),
            ["callee"], [new("callee", RoleHealthStatus.Unhealthy, 1, 1)]);
        var dependency = new DomainDependencyInfo("Sender", "caller", "Receiver", "callee", operationId, "Caller")
        {
            RequiredRole = requiresOwner ? "callee" : null
        };
        var topology = new ApplicationTopologySnapshot(true, [dependency])
        {
            Deployment = ApplicationDeployment.Create(host.AppId, new Dictionary<string, ApplicationPlacement>
            {
                [host.AppId] = new() { Roles = [] },
                [source.AppId] = new() { Roles = ["caller"] },
                [target.AppId] = new() { Roles = ["callee"] }
            }),
            Roles = new Dictionary<string, ApplicationRoleDefinition>
            {
                ["caller"] = new("caller", "Sender", "Sender.Role"),
                ["callee"] = new("callee", "Receiver", "Receiver.Role")
            }
        };

        var targetService = Registered(target);
        if (!registered) targetService.Instances.Clear();
        var catalog = new List<DomainInfo> { new() { Id = "Sender" } };
        if (listed) catalog.Add(new() { Id = "Receiver" });
        var evidence = new DiscoveryEvidence(at, new ElectionConfig(), [Registered(source), targetService],
            catalog, topology, new CurrentInstanceSnapshot { CurrentInstance = host });

        var call = evidence.Calls.Should().ContainSingle().Subject;
        call.Definition.Operation.Should().Be(operationId);
        call.Route.Should().Be(route);
        call.Risk.Should().Be(risk);
        evidence.RoleById["callee"].Provenance.Should().Be(registered ? "Heartbeat" : "Offline");
    }

    [Theory]
    [InlineData(RoleHealthStatus.Unhealthy, "a-peer", "Heartbeat", 1)]
    [InlineData(RoleHealthStatus.Degraded, "a-peer", "Heartbeat", 1)]
    [InlineData(RoleHealthStatus.Initializing, "a-peer", "Heartbeat", 1)]
    [InlineData(RoleHealthStatus.Healthy, "z-self", "Local", 3)]
    [InlineData(RoleHealthStatus.Unobserved, "z-self", "Local", 3)]
    public void Roles_WhenReportsDisagree_ShouldKeepTheWorstCoverageAndPreferLocalOnATie(
        RoleHealthStatus peerStatus, string expectedInstance, string provenance, int observed)
    {
        var self = Receiver("z-self", RoleHealthStatus.Unhealthy);
        var peer = Receiver("a-peer", peerStatus);
        var role = CaptureReceiver(self, [self, peer, Receiver("missing"), Receiver("inactive", RoleHealthStatus.Inactive)])
            .RoleById["callee"];

        var worst = role.Worst!;
        worst.InstanceId.Should().Be(expectedInstance);
        worst.Report!.ObservedCount.Should().Be(observed);
        role.Provenance.Should().Be(provenance);
        role.Local!.Status.Should().Be(RoleHealthStatus.Healthy);
        role.Replicas.Single(item => item.IsCurrentHost).Report!.Status.Should().Be(RoleHealthStatus.Healthy);
        role.Replicas.Single(item => item.InstanceId == "a-peer").Report!.Status.Should().Be(peerStatus);
        role.Replicas.Single(item => item.InstanceId == "missing").Report.Should().BeNull();
        role.Replicas.Single(item => item.InstanceId == "inactive").Report!.Status.Should().Be(RoleHealthStatus.Inactive);
        role.ReportCount.Should().Be(3);
        role.HasCoverageGap.Should().BeTrue();
    }

    [Fact]
    public void Roles_WhenLocalHostIsNotRegistered_ShouldDistinguishMissingUnobservedAndOffline()
    {
        var host = Receiver("local");
        var offline = CaptureReceiver(host, []).RoleById["callee"];
        var missing = CaptureReceiver(host, [Receiver("peer")]).RoleById["callee"];
        var unobserved = CaptureReceiver(host, [Receiver("peer", RoleHealthStatus.Unobserved)]).RoleById["callee"];
        var partial = CaptureReceiver(host, [Receiver("peer", RoleHealthStatus.Healthy)]).RoleById["callee"];

        offline.Status.Should().BeNull();
        offline.Provenance.Should().Be("Offline");
        missing.Status.Should().BeNull();
        missing.Provenance.Should().Be("Missing");
        unobserved.Status.Should().Be(RoleHealthStatus.Unobserved);
        unobserved.HasCoverageGap.Should().BeTrue();
        partial.Status.Should().Be(RoleHealthStatus.Healthy);
        partial.HasCoverageGap.Should().BeTrue();
        CaptureReceiver(host, [host]).RoleById["callee"].HasCoverageGap.Should().BeFalse();
    }

    [Fact]
    public void LocalRegistration_WhenInstanceIdIsReused_ShouldKeepThePreviousRunsOwnReport()
    {
        var local = Receiver("worker", run: Guid.Parse("c41cbfdf-32fd-4fc0-a272-08b3deca1d81"));
        var previous = Receiver("worker", RoleHealthStatus.Unhealthy, Guid.Parse("200f6acc-f951-43d2-979a-faf233d78c51"));
        var evidence = CaptureReceiver(local, [previous]);
        evidence.LocalRegistration.Should().BeNull();
        evidence.RoleById["callee"].Status.Should().Be(RoleHealthStatus.Unhealthy);
        evidence.RoleById["callee"].Local!.Status.Should().Be(RoleHealthStatus.Healthy);
        CaptureReceiver(local, [Receiver("worker")]).LocalRegistration.Should().BeNull();
        CaptureReceiver(local, [local]).LocalRegistration.Should().NotBeNull();
    }

    [Fact]
    public void Heartbeat_uses_the_reporting_instances_policy_when_the_querying_host_differs()
    {
        var at = DateTime.UnixEpoch.AddHours(1);
        var state = Instance("peer", "peer-1", at.AddSeconds(-18));
        var policy = new ElectionConfig();
        var legacy = new InstanceRow(state, at, policy);
        state.Diagnostics = new(null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(16), null, null);
        var detached = new InstanceRow(ServiceDiscoverySnapshot.Copy(state), at, policy);
        state.Diagnostics = null;

        legacy.Health.Should().Be("Healthy");
        detached.Health.Should().Be("Offline");
        detached.Period.Should().Be(5);
        detached.Ttl.Should().Be(16);
    }

    [Fact]
    public void ReplicaEvidence_ReusedInstanceAndIdenticalShortIds_DoNotMixProbesOrChangeRegistrationCount()
    {
        var currentId = Guid.Parse("7cba53bf-0000-4000-8000-00000000000a");
        var priorId = Guid.Parse("7cba53bf-0000-4000-8000-00000001000a");
        var host = Receiver("worker", run: currentId);
        var directory = CaptureReceiver(host, [host, Receiver("peer", RoleHealthStatus.Unhealthy)]);
        var now = DateTimeOffset.UnixEpoch;
        var current = new ReplicaSummary("prod", "receiver", "worker", currentId, now, now, null, [], [], true,
            new(now, Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, [], 200), false);
        var previous = current with { RunId = priorId, StartedAt = now.AddHours(-1),
            Readiness = new(now.AddMinutes(-1), Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, [], 503) };
        var unknown = previous with { RunId = Guid.NewGuid(), InstanceId = "gone" };
        var board = new ReplicaEvidence(directory, "receiver", [previous, current, unknown], false, true);

        Assert.Equal(2, board.Current.Length);
        Assert.Equal(200, Assert.Single(board.Current, row => row.Local).Summary!.Readiness!.StatusCode);
        Assert.Equal("Legacy", Assert.Single(board.Current, row => !row.Local).Status);
        var replaced = Assert.Single(board.History, row => row.Status == "Replaced");
        Assert.Equal(503, replaced.Summary!.Readiness!.StatusCode);
        Assert.Equal(currentId, replaced.Successor);
        Assert.Null(Assert.Single(board.History, row => row.InstanceId == "gone").Successor);
        var failed = new ReplicaEvidence(directory, "receiver", [], true, true);
        Assert.Equal("ReadFailed", Assert.Single(failed.Current, row => row.Local).Status);
        Assert.Equal(RoleHealthStatus.Unhealthy, Assert.Single(failed.Current, row => !row.Local).Report("callee")!.Status);
    }

    private static InstanceState Receiver(string id, RoleHealthStatus? status = null, Guid? run = null)
    {
        var state = Instance("receiver", id, DateTime.UnixEpoch);
        state.Diagnostics = new(null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(46), ["callee"],
            status is { } value ? [new("callee", value, 2, value is RoleHealthStatus.Inactive or RoleHealthStatus.Unobserved ? 0 : 1)] : null)
        {
            Publication = run is { } runId ? new(runId, DateTimeOffset.UnixEpoch, true) : null
        };
        return state;
    }

    private static DiscoveryEvidence CaptureReceiver(InstanceState host, InstanceState[] instances)
    {
        var service = new RegisteredServiceStatus
        {
            AppId = host.AppId, AppName = host.AppName, Instances = instances.ToDictionary(item => item.InstanceId)
        };
        var topology = new ApplicationTopologySnapshot(true, [])
        {
            Deployment = ApplicationDeployment.Create(host.AppId, new Dictionary<string, ApplicationPlacement>
            {
                [host.AppId] = new() { Roles = ["callee"] }
            }),
            Roles = new Dictionary<string, ApplicationRoleDefinition> { ["callee"] = new("callee", "Receiver", "Receiver.Role") },
            LocalRoleHealth = new(host.AppId, host.AppName, null,
                [new("callee", "Receiver", "callee", host.AppId, RoleHealthStatus.Healthy, 3, 3)])
        };
        return new DiscoveryEvidence(DateTime.UnixEpoch, new ElectionConfig(), [service], [], topology,
            new CurrentInstanceSnapshot { CurrentInstance = host });
    }

    private static InstanceState Instance(string app, string id, DateTime heartbeat) => new()
    {
        AppId = app, InstanceId = id, AppName = app, ProjectName = "Test", LastHeartbeatTime = heartbeat
    };

    private static RegisteredServiceStatus Registered(InstanceState instance) => new()
    {
        AppId = instance.AppId, AppName = instance.AppName, Instances = new() { [instance.InstanceId] = instance }
    };
}
