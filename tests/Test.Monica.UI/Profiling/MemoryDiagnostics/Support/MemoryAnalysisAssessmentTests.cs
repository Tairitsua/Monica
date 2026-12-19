using AwesomeAssertions;
using Monica.Profiling.MemoryDiagnostics.Models;
using Monica.Profiling.UI.MemoryDiagnostics.Support;
using Xunit;

namespace Test.Monica.Profiling.MemoryDiagnostics.Support;

public sealed class MemoryAnalysisAssessmentTests
{
    [Theory]
    [InlineData(0, 80, 200, "Unreported")]
    [InlineData(1000, 0, 200, "Unreported")]
    [InlineData(1000, 800, 679, "Headroom")]
    [InlineData(1000, 800, 680, "Approaching")]
    [InlineData(1000, 800, 800, "Breached")]
    public void HostStanding_WhenCapacityOrLoadChanges_ShouldRespectTheRuntimeThreshold(
        long available, long threshold, long load, string expected)
    {
        var assessment = new MemoryAnalysisAssessment(new MemorySnapshot
        {
            LastCollection = new GcDetails
            {
                TotalAvailableMemoryBytes = available,
                HighMemoryLoadThresholdBytes = threshold,
                MemoryLoadBytes = load
            }
        });

        assessment.HostStanding.Should().Be(Enum.Parse<HostMemoryStanding>(expected));
    }
}
