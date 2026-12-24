using AwesomeAssertions;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.UI.ObservableInstance.Models;
using Xunit;

namespace Test.Monica.UI.ObservableInstance;

public sealed class ObservableInstanceHealthTests
{
    [Fact]
    public void Counts_PreserveUnknownHealthAndNeverDependOnDetailedEntries()
    {
        var now = DateTime.UtcNow;
        var resource = new RuntimeResource("worker", "generation", "Worker", typeof(object), null, null,
            "current", RuntimeResourceHealth.Unknown, now, now);
        var evidence = new ExceptionWindow(5194, 10, 10, 0, 5184, 0, false, now, []);
        var capture = new ObservableInstanceCapture(now,
            [new(resource, evidence, now), new(resource with { InstanceId = "other", Health = RuntimeResourceHealth.Healthy }, null, now)]);
        capture.UnknownCount.Should().Be(1);
        capture.RetainedExceptions.Should().Be(10);
        capture.LifetimeExceptions.Should().Be(5194);
    }
}
