using Monica.Logging.Providers.Serilog.Support;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Test.Monica.Logging.Providers.Serilog.Support;

public sealed class UniqueOverSpanFilterTests
{
    private static readonly TimeSpan _span = TimeSpan.FromSeconds(10);

    [Fact]
    public void IsEnabled_WhenWindowExpires_ShouldAdmitAtExactBoundaryWithoutRenewingOnHits()
    {
        var clock = new TestTimeProvider();
        var filter = new UniqueOverSpanFilter(_ => true, _span, clock);
        var message = CreateEvent("first");

        Assert.True(filter.IsEnabled(message));
        clock.Advance(_span - TimeSpan.FromTicks(1));
        Assert.False(filter.IsEnabled(message));
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(filter.IsEnabled(message));
        Assert.False(filter.IsEnabled(message));
    }

    [Fact]
    public async Task IsEnabled_WhenSameMessageArrivesConcurrently_ShouldAdmitOnlyOnce()
    {
        var filter = new UniqueOverSpanFilter(_ => true, _span, new TestTimeProvider());
        var message = CreateEvent("same");
        var results = await Task.WhenAll(Enumerable.Range(0, 64)
            .Select(_ => Task.Run(() => filter.IsEnabled(message), TestContext.Current.CancellationToken)));

        Assert.Single(results, result => result);
    }

    [Fact]
    public void IsEnabled_WhenCapacityIsFull_ShouldDeduplicateTrackedKeysAndNotTrackNewKeys()
    {
        var clock = new TestTimeProvider();
        var filter = new UniqueOverSpanFilter(_ => true, _span, clock, maxEntries: 2);
        var first = CreateEvent("first");
        var second = CreateEvent("second");
        var overflow = CreateEvent("overflow");

        Assert.True(filter.IsEnabled(first));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(filter.IsEnabled(second));
        Assert.False(filter.IsEnabled(first));
        Assert.False(filter.IsEnabled(second));
        Assert.True(filter.IsEnabled(overflow));
        Assert.True(filter.IsEnabled(overflow));
        Assert.True(filter.IsEnabled(CreateEvent("another")));

        clock.Advance(_span - TimeSpan.FromSeconds(1));
        Assert.True(filter.IsEnabled(overflow));
        Assert.False(filter.IsEnabled(overflow));
        Assert.False(filter.IsEnabled(second));
        Assert.True(filter.IsEnabled(first));
        Assert.True(filter.IsEnabled(first));
    }

    [Fact]
    public void IsEnabled_WhenPredicateExcludesEvent_ShouldAlwaysAdmitWithoutTracking()
    {
        var enabled = false;
        var filter = new UniqueOverSpanFilter(_ => enabled, _span, new TestTimeProvider());
        var message = CreateEvent("untracked");

        Assert.True(filter.IsEnabled(message));
        Assert.True(filter.IsEnabled(message));
        enabled = true;
        Assert.True(filter.IsEnabled(message));
        Assert.False(filter.IsEnabled(message));
    }

    [Fact]
    public void Constructor_WhenArgumentsAreInvalid_ShouldRejectThem()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniqueOverSpanFilter(_ => true, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniqueOverSpanFilter(_ => true, -_span));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniqueOverSpanFilter(_ => true, _span, maxEntries: 0));
        Assert.Throws<ArgumentNullException>(() => new UniqueOverSpanFilter(null!, _span));
        Assert.Throws<ArgumentNullException>(() => new UniqueOverSpanFilter(_ => true, _span).IsEnabled(null!));
    }

    private static LogEvent CreateEvent(string value) =>
        new(DateTimeOffset.UnixEpoch, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Message {Value}"), [new LogEventProperty("Value", new ScalarValue(value))]);

    private sealed class TestTimeProvider : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _timestamp, duration.Ticks);
    }
}
