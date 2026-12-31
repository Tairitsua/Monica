using AwesomeAssertions;
using Monica.OpenTelemetry.InProcessCollector.Models;
using Monica.OpenTelemetry.UI.Support;
using Xunit;

namespace Test.Monica.OpenTelemetry.UI.Support;

public sealed class OpenTelemetrySelectionIdentityTests
{
    [Fact]
    public void ReconcileInstrument_WhenNativeIdMatches_ShouldUseItWithoutFallingBackToDisplayMetadata()
    {
        var previous = CreateInstrument(instrumentId: "opaque-1");
        var unrelated = CreateInstrument(instrumentId: "opaque-2");
        var matching = CreateInstrument(instrumentId: "opaque-1", meterName: "Changed.Metadata", meterVersion: "2");

        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, [unrelated, matching])
            .Should().BeSameAs(matching);
        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, [unrelated]).Should().BeNull();
    }

    [Fact]
    public void ReconcileInstrument_WhenTwoCandidatesHaveTheNativeId_ShouldRejectAmbiguousIdentity()
    {
        var previous = CreateInstrument(instrumentId: "opaque-1");
        var first = CreateInstrument(instrumentId: "opaque-1");
        var second = CreateInstrument(instrumentId: "opaque-1", meterVersion: "2");

        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, [first, second]).Should().BeNull();
        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, []).Should().BeNull();
    }

    [Fact]
    public void ReconcileInstrument_WhenNativeIdDiffersOnlyInCase_ShouldKeepOrdinalIdentity()
    {
        var previous = CreateInstrument(instrumentId: "Opaque-1");
        var different = CreateInstrument(instrumentId: "opaque-1");

        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, [different]).Should().BeNull();
    }

    [Fact]
    public void ReconcileInstrument_WhenSameMetadataIsPublishedAgain_ShouldClearThePreviousSelection()
    {
        var previous = CreateInstrument("retired");
        var replacements = new[] { CreateInstrument("first"), CreateInstrument("second") };

        OpenTelemetrySelectionIdentity.ReconcileInstrument(previous, replacements).Should().BeNull();
    }

    [Fact]
    public void ReconcileSeries_WhenTagOrderChanges_ShouldMatchExactRawKeysAndValues()
    {
        const string key = "raw\u001E\u001F\uD800";
        var previous = CreateSeries(key, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [""] = "",
            ["z"] = "last",
            ["\uD800"] = "first surrogate",
            ["\uD801"] = "second surrogate"
        });
        var matching = CreateSeries(key, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["\uD801"] = "second surrogate",
            ["\uD800"] = "first surrogate",
            ["z"] = "last",
            [""] = ""
        }, value: 99);

        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [matching]).Should().BeSameAs(matching);
    }

    [Fact]
    public void ReconcileSeries_WhenLoneSurrogateKeysDiffer_ShouldKeepTheirRawIdentityDistinct()
    {
        var previous = CreateSeries("\uD800", new Dictionary<string, string> { ["\uD800"] = "value" });
        var differentKey = CreateSeries("\uD801", new Dictionary<string, string> { ["\uD800"] = "value" });
        var differentTag = CreateSeries("\uD800", new Dictionary<string, string> { ["\uD801"] = "value" });
        var matching = CreateSeries("\uD800", new Dictionary<string, string> { ["\uD800"] = "value" });

        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [differentKey, differentTag, matching])
            .Should().BeSameAs(matching);
        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [differentKey, differentTag]).Should().BeNull();
    }

    [Fact]
    public void ReconcileSeries_WhenProviderUsesCaseInsensitiveKeys_ShouldStillCompareOrdinalTagNames()
    {
        var previous = CreateSeries("same key", new Dictionary<string, string> { ["Tag"] = "value" });
        var different = CreateSeries("same key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["tag"] = "value" });
        var matching = CreateSeries("same key",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Tag"] = "value" });

        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [different]).Should().BeNull();
        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [different, matching]).Should().BeSameAs(matching);
    }

    [Fact]
    public void ReconcileSeries_WhenValueCaseOrTagPresenceChanges_ShouldRejectTheCandidate()
    {
        var previous = CreateSeries("same key", new Dictionary<string, string> { ["Tag"] = "" });
        var absent = CreateSeries("same key", new Dictionary<string, string>());
        var previousValue = CreateSeries("same key", new Dictionary<string, string> { ["Tag"] = "Value" });
        var differentValue = CreateSeries("same key", new Dictionary<string, string> { ["Tag"] = "value" });

        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [absent]).Should().BeNull();
        OpenTelemetrySelectionIdentity.ReconcileSeries(previousValue, [differentValue]).Should().BeNull();
    }

    [Fact]
    public void ReconcileSeries_WhenExactTagIdentityIsDuplicated_ShouldRejectAmbiguityWithoutComparingMeasurements()
    {
        var previous = CreateSeries("exact", new Dictionary<string, string> { ["tag"] = "value" });
        var first = CreateSeries("exact", new Dictionary<string, string> { ["tag"] = "value" }, value: 1);
        var second = CreateSeries("exact", new Dictionary<string, string> { ["tag"] = "value" }, value: 2);

        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, [first, second]).Should().BeNull();
        OpenTelemetrySelectionIdentity.ReconcileSeries(previous, []).Should().BeNull();
    }

    private static InstrumentSnapshot CreateInstrument(
        string instrumentId,
        string meterName = "Native.Meter",
        string meterVersion = "1") => new()
    {
        InstrumentId = instrumentId,
        MeterName = meterName,
        MeterVersion = meterVersion,
        Name = "native.value",
        Kind = "Gauge"
    };

    private static TagSetSamples CreateSeries(string key, IReadOnlyDictionary<string, string> tags, double value = 1) => new()
    {
        Key = key,
        Tags = tags,
        CurrentValue = value,
        Samples = [new MetricPointSnapshot(DateTimeOffset.UnixEpoch, value)]
    };
}
