using System.Diagnostics.Metrics;
using AwesomeAssertions;
using Monica.Core.Results;
using Monica.OpenTelemetry.InProcessCollector.Facades;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Test.Monica.OpenTelemetry.Support;
using Xunit;

namespace Test.Monica.OpenTelemetry.InProcessCollector.Facades;

public sealed class OpenTelemetryFacadeTests
{
    [Fact]
    public async Task GetDashboardSnapshot_WhenSeriesIsSelected_ShouldOnlyIncludeItsRetainedHistory()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var factory = new OpenTelemetryTestApplicationFactory(samplesPerSeries: 2);
        await using var application = await factory.CreateAsync(cancellationToken: cancellation);
        await using var scope = application.CreateScope(cancellation);
        using var meter = scope.Resolve<IMeterFactory>().Create(new MeterOptions(factory.MeterName));
        var histogram = meter.CreateHistogram<double>("duration");
        histogram.Record(10);
        histogram.Record(20);
        histogram.Record(30);
        histogram.Record(50, new KeyValuePair<string, object?>("route", "tagged"));
        var facade = scope.Resolve<OpenTelemetryFacade>();

        var registry = RequireSnapshot(await facade.GetDashboardSnapshotAsync(null, null));
        var instrument = registry.Instruments.Should().ContainSingle().Which;
        var summary = instrument.TagSets.Single(series => series.Key.Length == 0);
        summary.RetainedSampleCount.Should().Be(2);
        summary.CurrentValue.Should().Be(30);
        summary.Delta.Should().Be(10);
        summary.Samples.Should().BeEmpty();
        summary.Histogram.Should().BeNull();

        var focused = RequireSnapshot(await facade.GetDashboardSnapshotAsync(instrument.InstrumentId, summary.Key));
        var selected = focused.Instruments.Single().TagSets.Single(series => series.Key == summary.Key);
        selected.Samples.Select(sample => sample.Value).Should().Equal(20, 30);
        selected.Histogram!.P50.Should().Be(25);
        var other = focused.Instruments.Single().TagSets.Single(series => series.Key != summary.Key);
        other.RetainedSampleCount.Should().Be(1);
        other.Samples.Should().BeEmpty();
        other.Histogram.Should().BeNull();
        ((IList<InstrumentSnapshot>)focused.Instruments).IsReadOnly.Should().BeTrue();
        ((IList<TagSetSamples>)focused.Instruments.Single().TagSets).IsReadOnly.Should().BeTrue();
        ((IDictionary<string, string>)other.Tags).IsReadOnly.Should().BeTrue();
        ((IList<MetricPointSnapshot>)selected.Samples).IsReadOnly.Should().BeTrue();
        ((IList<HistogramBucketSnapshot>)selected.Histogram.Buckets).IsReadOnly.Should().BeTrue();

        histogram.Record(40);
        selected.Samples.Select(sample => sample.Value).Should().Equal(20, 30);
        var complete = RequireSnapshot(await facade.GetSnapshotAsync());
        var allSeries = complete.Instruments.Single().TagSets;
        allSeries.Single(series => series.Key == summary.Key).Samples.Select(sample => sample.Value)
            .Should().Equal(30, 40);
        allSeries.Single(series => series.Key != summary.Key).Samples.Should().ContainSingle().Which.Value.Should().Be(50);
    }

    private static OpenTelemetrySnapshot RequireSnapshot(Result<OpenTelemetrySnapshot> result)
    {
        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNullOrEmpty();
        result.Data.Should().NotBeNull();
        return result.Data!;
    }
}
