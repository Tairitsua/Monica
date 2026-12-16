using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.UI.UIObservableInstance.Models;
using Xunit;

namespace Test.Monica.UI.UIObservableInstance;

public sealed class ObservableInstanceHealthTests
{
    [Theory]
    [InlineData(null, HealthState.Unknown)]
    [InlineData(LogLevel.None, HealthState.Unknown)]
    [InlineData(LogLevel.Trace, HealthState.Healthy)]
    [InlineData(LogLevel.Debug, HealthState.Healthy)]
    [InlineData(LogLevel.Information, HealthState.Healthy)]
    [InlineData(LogLevel.Warning, HealthState.Unhealthy)]
    [InlineData(LogLevel.Error, HealthState.Unhealthy)]
    [InlineData(LogLevel.Critical, HealthState.Unhealthy)]
    public void Health_WhenTheMappedLevelChanges_ShouldMatchTheFrozenWorkspaceRegardlessOfExceptionHistory(
        LogLevel? level, HealthState expected)
    {
        var snapshot = new ObservableInstanceSnapshot
        {
            Identity = new("worker", "generation"),
            InstanceName = "Worker",
            CurrentState = new(null, null, null),
            CurrentLogLevel = level,
            History = []
        };
        var row = new ObservableInstanceViewModel { CurrentLogLevel = level, HasExceptions = true };

        ObservableInstanceCapture.Health(snapshot).Should().Be(expected);
        row.HealthState.Should().Be(expected);
        row.IsUnhealthy.Should().Be(expected == HealthState.Unhealthy);
    }
}
