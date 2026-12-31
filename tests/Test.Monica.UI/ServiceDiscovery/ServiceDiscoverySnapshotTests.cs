using AwesomeAssertions;
using Monica.ServiceDiscovery.Models;
using Monica.ServiceDiscovery.UI.State;
using Xunit;

namespace Test.Monica.ServiceDiscovery.UI;

public sealed class ServiceDiscoverySnapshotTests
{
    [Fact]
    public void Copy_ShouldOwnAllMutableRegistrationEvidence()
    {
        var registration = ServiceDiscoveryCaptureContractTests.CreateInstance();
        var member = ServiceDiscoverySnapshot.Copy(registration);
        registration.DomainNames.Clear();
        registration.Metadata["TRACE"] = "new provider evidence";
        registration.Status = ServiceStatus.Running;
        registration.BuildTime = registration.BuildTime.AddHours(1);
        registration.AssemblyVersion = "2.0.0";
        registration.ReleaseVersion = "release-2";

        member.ProjectName.Should().Be("Operations");
        member.DomainNames.Should().Equal("Dispatch");
        member.Metadata["TRACE"].Should().Be("original evidence");
        member.Status.Should().Be(ServiceStatus.Error);
        member.IsLeader.Should().BeTrue();
        member.BuildTime.Should().Be(new DateTime(2026, 10, 9, 0, 0, 0, DateTimeKind.Utc));
        member.AssemblyVersion.Should().Be("1.2.3");
        member.ReleaseVersion.Should().Be("release-1");
        member.RegistrationTime.Should().Be(new DateTime(2026, 10, 9, 1, 0, 0, DateTimeKind.Utc));
        member.LastHeartbeatTime.Should().Be(new DateTime(2026, 10, 9, 2, 0, 0, DateTimeKind.Utc));

        member.Metadata["trace"] = "inspector-local evidence";
        registration.Metadata["trace"].Should().Be("new provider evidence");
    }

    [Fact]
    public void Refresh_ShouldRetainOnlyBoundedDisappearanceFactsAcrossMissingServicesAndFrozenInspectors()
    {
        var host = ServiceDiscoveryCaptureContractTests.CreateInstance();
        var start = host.LastHeartbeatTime;
        DiscoveryEvidence Capture(DiscoveryEvidence? previous, int seconds, string? id, int retention = 1)
        {
            var service = new RegisteredServiceStatus { AppId = host.AppId, AppName = host.AppName };
            if (id is not null)
            {
                var instance = ServiceDiscoverySnapshot.Copy(host);
                instance.InstanceId = id;
                service.Instances.Add(id, instance);
            }
            return new DiscoveryEvidence(start.AddSeconds(seconds), new ElectionConfig(), id is null ? [] : [service],
                [], new ApplicationTopologySnapshot(false, []), new CurrentInstanceSnapshot { CurrentInstance = host },
                previous, retention);
        }

        var original = Capture(null, 0, "first");
        var absent = Capture(original, 1, null);
        var returned = Capture(absent, 2, "second");
        var latest = Capture(returned, 3, "third");
        var disabled = Capture(latest, 4, "fourth", 0);

        original.Services.Single().EvictedInstances.Should().BeEmpty();
        var retained = returned.Services.Single().EvictedInstances.Should().ContainSingle().Which;
        retained.InstanceId.Should().Be("first");
        retained.EvictionTime.Should().Be(start.AddSeconds(1));
        retained.IsLeader.Should().BeTrue();
        retained.LastHeartbeatTime.Should().Be(host.LastHeartbeatTime);
        retained.RegistrationTime.Should().Be(host.RegistrationTime);
        retained.AssemblyVersion.Should().Be(host.AssemblyVersion);
        latest.Services.Single().EvictedInstances.Should().ContainSingle().Which.InstanceId.Should().Be("second");
        disabled.Services.Single().EvictedInstances.Should().BeEmpty();
    }
}
